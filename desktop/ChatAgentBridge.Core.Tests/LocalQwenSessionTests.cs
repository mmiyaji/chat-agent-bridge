using System.Text.Json;
using ChatAgentBridge.Core.AppServer;
using ChatAgentBridge.Core.ClaudeCode;
using ChatAgentBridge.Core.Sessions;

namespace ChatAgentBridge.Core.Tests;

public sealed class LocalQwenSessionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cab-qwen-local-").FullName;
    private readonly Guid _id = Guid.NewGuid();
    private const string Stamp = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private BridgeSettings Settings => new()
    {
        WorkspaceRoot = _root, TrustedWorkspaceRoots = _root,
        AgentMode = "exec", AgentProvider = AgentProfile.Qwen, AgentExecutable = "qwen",
        AgentPermissionMode = "inherit", AgentArguments = AgentProfile.DefaultQwenArguments,
        MattermostAllowDirectMessages = true, MattermostToken = "test", MattermostAllowedUserIds = "100",
        MattermostServerUrl = "https://cab.invalid",
        SlackAllowDirectMessages = true, SlackBotToken = "test", SlackAppToken = "test-app", SlackAllowedUserIds = "100",
        DiscordAllowDirectMessages = true, DiscordBotToken = "test", DiscordAllowedUserIds = "100"
    };

    private LocalQwenSession Fixture(Guid? id = null)
    {
        var sessionId = id ?? _id;
        var dir = Directory.CreateDirectory(Path.Combine(_root, "profile", "projects", "example", "chats"));
        var transcript = Path.Combine(dir.FullName, sessionId.ToString("D") + ".jsonl");
        File.WriteAllText(transcript, "{}");
        return new(sessionId, _root, transcript, Stamp, null, DateTimeOffset.UtcNow);
    }

    private string ListRow(LocalQwenSession session, string? customTitle = null) => JsonSerializer.Serialize(new
    {
        sessionId = session.Id, cwd = session.Workspace, filePath = session.TranscriptPath,
        customTitle, mtime = "2026-12-08T12:00:00Z", prompt = "PRIVATE PROMPT NEVER USED AS TITLE"
    });

    [Fact]
    public void ListUsesExactWorkspaceAndSafeTitle()
    {
        var selected = Fixture();
        var row = Assert.Single(LocalQwenSessions.ParseList(ListRow(selected, "A\u202E\u0001B"), Settings, Stamp));
        Assert.Equal(_id, row.Id);
        Assert.Equal("AB", row.Title);
        Assert.Equal(Stamp, row.RuntimeStamp);
        Assert.Equal(selected.TranscriptPath, row.TranscriptPath);
        Assert.Null(Assert.Single(LocalQwenSessions.ParseList(ListRow(selected), Settings, Stamp)).Title);
        Assert.Empty(LocalQwenSessions.ParseList(ListRow(selected with { Workspace = Path.GetTempPath() }), Settings, Stamp));
        Assert.Empty(LocalQwenSessions.ParseList(ListRow(selected with { Id = Guid.NewGuid() }), Settings, Stamp));
        Assert.Throws<JsonException>(() => LocalQwenSessions.ParseList(ListRow(selected) + "\n" + ListRow(selected), Settings, Stamp));
    }

    [Fact]
    public void LiveRecordsFailClosedAndMatchOnlyExactUuid()
    {
        Assert.Equal(LocalClaudeAvailability.Ready, LocalQwenSessions.CheckLiveRecords("", _id));
        var row = JsonSerializer.Serialize(new { sessionId = _id, kind = "tui", pid = 42 });
        Assert.Equal(LocalClaudeAvailability.InUse, LocalQwenSessions.CheckLiveRecords(row, _id));
        Assert.Equal(LocalClaudeAvailability.Ready, LocalQwenSessions.CheckLiveRecords(row, Guid.NewGuid()));
        Assert.Equal(LocalClaudeAvailability.Unknown, LocalQwenSessions.CheckLiveRecords("{}", _id));
        Assert.ThrowsAny<JsonException>(() => LocalQwenSessions.CheckLiveRecords("not JSON", _id));
    }

    [Theory]
    [InlineData("mattermost")]
    [InlineData("slack")]
    [InlineData("discord")]
    public async Task ApprovalAndEveryTurnKeepOriginalIdAndTrustScope(string transport)
    {
        var s = Settings;
        var key = ChatSessionScope.Create(transport, "300", "200", "100",
            transport == "mattermost" ? s.MattermostServerUrl : null);
        var anotherThread = key with { ThreadId = "201" };
        var session = Fixture() with { RuntimeStamp = Stamp };
        var store = new SessionStore(_root);
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        Task<LocalClaudeAvailability> Ready(BridgeSettings _, LocalQwenSession __, CancellationToken ___) =>
            Task.FromResult(LocalClaudeAvailability.Ready);

        Assert.False(await store.TryAttachLocalQwenAsync(key, s, session, expires,
            (_, _, _) => Task.FromResult(LocalClaudeAvailability.InUse)));
        Assert.False(await store.TryAttachLocalQwenAsync(key, s, session, DateTimeOffset.UtcNow, Ready));
        Assert.False(await store.TryAttachLocalQwenAsync(key, s with { AgentPermissionMode = "full-access" }, session, expires, Ready));
        Assert.True(await store.TryAttachLocalQwenAsync(key, s, session, expires, Ready));
        Assert.False(await store.TryAttachLocalQwenAsync(anotherThread, s, session, expires, Ready));
        var bound = Assert.Single(await store.ListAsync());
        Assert.True(bound.HasLocalQwenProvenance());
        Assert.Null(bound.FirstApprovalFingerprint);
        Assert.Null(bound.DisplayName);
        Assert.False(SessionStore.IsLocalQwenChatBindingValid(bound, anotherThread, s));
        Assert.Equal(AgentProfile.Qwen, ConversationAgentService.ProviderOf(bound));
        var fake = new GuardedRunner(session);
        var runner = new SessionAgentRunner(store, fake);
        var rotated = s with { MattermostToken = "new", SlackBotToken = "new", DiscordBotToken = "new" };
        Assert.False((await runner.RunAsync(key, rotated, "continue")).Success);
        Assert.Equal(0, fake.Count);
        for (var i = 0; i < 2; i++)
            Assert.True((await runner.RunAsync(key, s, "continue")).Success);
        fake.ReturnWrongId = true;
        var wrong = await runner.RunAsync(key, s, "continue");
        Assert.False(wrong.Success);
        Assert.Empty(wrong.Output);
        Assert.Equal(3, fake.Count);
        var after = Assert.Single(await store.ListAsync());
        Assert.Equal(_id.ToString("D"), after.SessionId);
        Assert.True(after.HasLocalQwenProvenance());
        Assert.Equal(SessionStore.LocalQwenMarker, after.AgentArguments);
    }

    [Fact]
    public void AuthorizedOutputDiscardsDataFromOtherSession()
    {
        var ok = Record(_id);
        var wrong = Record(Guid.NewGuid());
        var good = CliSessionOutputParser.Parse(ok, AgentProfile.Qwen, _id.ToString("D"));
        Assert.Equal("text", good.FinalMessage);
        Assert.False(good.TurnFailed);
        var bad = CliSessionOutputParser.Parse(wrong, AgentProfile.Qwen, _id.ToString("D"));
        Assert.True(bad.TurnFailed);
        Assert.Null(bad.FinalMessage);
        Assert.Null(bad.SessionId);
    }

    [Fact]
    public void QwenPreviewDoesNotDisplaySameIdHistoricalAssistantOutput()
    {
        using var accumulator = new CliSessionOutputParser.Accumulator(AgentProfile.Qwen, _id.ToString("D"));
        var replay = JsonSerializer.Serialize(new { type = "assistant", session_id = _id,
            message = new { content = new[] { new { type = "text", text = "private history" } } } });
        Assert.Empty(accumulator.AddLine(replay));
        Assert.Null(accumulator.Snapshot().FinalMessage);
        accumulator.AddLine(Record(_id));
        Assert.Equal("text", accumulator.Snapshot().FinalMessage);
    }

    private static string Record(Guid id) => JsonSerializer.Serialize(new { type = "result", session_id = id, subtype = "success", result = "text" });

    private sealed class GuardedRunner(LocalQwenSession session) : IAgentRunner
    {
        public int Count { get; private set; }
        public bool ReturnWrongId { get; set; }

        public Task<AgentRunResult> RunAsync(BridgeSettings settings, string prompt, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Attached session must use guarded options.");

        public Task<AgentRunResult> RunWithOptionsAsync(BridgeSettings settings, string prompt, AppServerRunOptions options,
            CancellationToken cancellationToken = default)
        {
            Count++;
            Assert.Equal("continue", prompt);
            Assert.Equal("inherit", settings.AgentPermissionMode);
            Assert.Equal(session.Id.ToString("D"), settings.AuthorizedCliSessionId);
            Assert.Equal(session.Id, options.LocalQwenResume?.Id);
            Assert.Equal(session.TranscriptPath, options.LocalQwenResume?.TranscriptPath);
            Assert.Equal(Stamp, options.LocalQwenResume?.RuntimeStamp);
            Assert.Contains("--resume", AgentProfile.BuildInvocation(settings).Arguments);
            return Task.FromResult(new AgentRunResult(true, 0, Record(ReturnWrongId ? Guid.NewGuid() : session.Id), ""));
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

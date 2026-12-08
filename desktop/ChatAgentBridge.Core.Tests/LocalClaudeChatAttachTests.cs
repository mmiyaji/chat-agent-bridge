using ChatAgentBridge.Core.AppServer;
using ChatAgentBridge.Core.ClaudeCode;
using ChatAgentBridge.Core.Sessions;

namespace ChatAgentBridge.Core.Tests;

public sealed class LocalClaudeChatAttachTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "cab-dm-attach-" + Guid.NewGuid().ToString("N"));

    public LocalClaudeChatAttachTests() => Directory.CreateDirectory(_path);

    private BridgeSettings Settings => new()
    {
        WorkspaceRoot = _path, TrustedWorkspaceRoots = _path, AgentMode = "exec",
        AgentProvider = AgentProfile.Claude, AgentExecutable = "claude",
        AgentPermissionMode = "read-only", MattermostAllowDirectMessages = true,
        MattermostServerUrl = "https://cab.invalid", MattermostAllowedUserIds = "owner",
        MattermostToken = "test-token"
    };

    private SessionKey Key(string thread = "thread") => ChatSessionScope.Create("mattermost", "dm", thread, "owner", Settings.MattermostServerUrl);
    private LocalClaudeSession Session => new(Guid.NewGuid(), _path, Path.Combine(_path, "config"), "Not shared", DateTimeOffset.UtcNow)
    { IsInteractiveTerminal = true };

    [Theory]
    [InlineData("!cab attach", ChatControlCommandKind.Attach)]
    [InlineData("attach", ChatControlCommandKind.None)]
    [InlineData("!cab attach arbitrary-session-id", ChatControlCommandKind.ReservedInvalid)]
    [InlineData("attach this file", ChatControlCommandKind.None)]
    public void AttachmentCommandDoesNotAcceptRemoteSessionIds(string command, ChatControlCommandKind expected)
        => Assert.Equal(expected, ChatControlCommand.Parse(command).Kind);

    [Fact]
    public async Task ExpiredBusyUntrustedAndUnauthorizedRequestsCreateNoBinding()
    {
        var store = new SessionStore(_path);
        var session = Session;
        var future = DateTimeOffset.UtcNow.AddMinutes(10);
        Assert.False(await store.TryAttachLocalClaudeAsync(Key(), Settings, session, future, _ => LocalClaudeAvailability.InUse));
        Assert.False(await store.TryAttachLocalClaudeAsync(Key(), Settings, session, future, _ => LocalClaudeAvailability.Unknown));
        Assert.False(await store.TryAttachLocalClaudeAsync(Key(), Settings, session, DateTimeOffset.UtcNow, _ => LocalClaudeAvailability.Ready));
        Assert.False(await store.TryAttachLocalClaudeAsync(Key(), Settings with { MattermostAllowedUserIds = "other" }, session, future, _ => LocalClaudeAvailability.Ready));
        Assert.False(await store.TryAttachLocalClaudeAsync(Key(), Settings with { MattermostAllowDirectMessages = false }, session, future, _ => LocalClaudeAvailability.Ready));
        Assert.False(await store.TryAttachLocalClaudeAsync(Key(), Settings with { TrustedWorkspaceRoots = Path.Combine(_path, "other") }, session, future, _ => LocalClaudeAvailability.Ready));
        Assert.False(await store.TryAttachLocalClaudeAsync(Key(), Settings with { MattermostServerUrl = "https://other.invalid" }, session, future, _ => LocalClaudeAvailability.Ready));
        Assert.False(await store.TryAttachLocalClaudeAsync(Key(), Settings, session with { IsInteractiveTerminal = false }, future, _ => LocalClaudeAvailability.Ready));
        Assert.Empty(await store.ListAsync());
    }

    [Fact]
    public async Task AttachingThenReplyingUsesExactResumeAndDoesNotOverridePermissions()
    {
        var store = new SessionStore(_path);
        var session = Session;
        var future = DateTimeOffset.UtcNow.AddMinutes(10);
        Assert.True(await store.TryAttachLocalClaudeAsync(Key(), Settings, session, future, _ => LocalClaudeAvailability.Ready));
        var binding = Assert.Single(await store.ListAsync());
        Assert.Equal("claude-local-dm-v1", binding.AgentArguments);
        Assert.Null(binding.AgentPermissionMode);
        Assert.Null(binding.FirstApprovalFingerprint);
        Assert.Null(binding.DisplayName);
        Assert.Equal(session.Id.ToString("D"), binding.SessionId);
        Assert.False(await store.TryAttachLocalClaudeAsync(Key("different"), Settings, session, future, _ => LocalClaudeAvailability.Ready));
        Assert.False(await store.TryAttachLocalClaudeAsync(Key(), Settings, Session, future, _ => LocalClaudeAvailability.Ready));

        var fake = new Runner(session.Id);
        var runner = new SessionAgentRunner(store, fake);
        Assert.False((await runner.RunAsync(Key(), Settings with { MattermostToken = "changed" }, "hi")).Success);
        Assert.False((await runner.RunAsync(Key(), Settings with { MattermostAllowedUserIds = "other" }, "hi")).Success);
        Assert.Equal(0, fake.Runs);
        Assert.True((await runner.RunAsync(Key(), Settings, "hi")).Success);
        Assert.True((await runner.RunAsync(Key(), Settings, "hi")).Success);
        Assert.True((await runner.RunAsync(Key(), Settings, "hi")).Success);
        Assert.Equal(3, fake.Runs);
        Assert.True(Assert.Single(await store.ListAsync()).HasLocalClaudeProvenance());
    }

    private sealed class Runner(Guid sessionId) : IAgentRunner
    {
        internal int Runs { get; private set; }
        public Task<AgentRunResult> RunAsync(BridgeSettings settings, string prompt, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Imported sessions must use the guarded resume route.");
        public Task<AgentRunResult> RunWithOptionsAsync(BridgeSettings settings, string prompt, AppServerRunOptions options,
            CancellationToken cancellationToken = default)
        {
            Runs++;
            Assert.Equal(sessionId, options.LocalClaudeResume?.Id);
            Assert.Equal("read-only", settings.AgentPermissionMode);
            Assert.Equal("hi", prompt);
            return Task.FromResult(new AgentRunResult(true, 0, "", "")
            {
                Claude = new ClaudeOutput(sessionId.ToString("D"), "reply", false, true) { HasResult = true }
            });
        }
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);
}

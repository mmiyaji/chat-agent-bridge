using ChatAgentBridge.Core.AppServer;
using ChatAgentBridge.Core.ClaudeCode;
using ChatAgentBridge.Core.Sessions;

namespace ChatAgentBridge.Core.Tests;

public sealed class CrossChatLocalSessionBindingTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cab-cross-chat-").FullName;

    private BridgeSettings Settings => new()
    {
        WorkspaceRoot = _root, TrustedWorkspaceRoots = _root, AgentMode = "exec",
        AgentProvider = AgentProfile.Claude, AgentExecutable = "claude", AgentPermissionMode = "read-only",
        MattermostAllowDirectMessages = true, MattermostToken = "mattermost-token",
        MattermostAllowedUserIds = "100", MattermostServerUrl = "https://cab.invalid",
        SlackAllowDirectMessages = true, SlackBotToken = "slack-bot", SlackAppToken = "slack-app",
        SlackAllowedUserIds = "100", DiscordAllowDirectMessages = true, DiscordAllowedUserIds = "100",
        DiscordBotToken = "discord-bot"
    };

    private SessionKey Key(string provider, string root = "200", string user = "100") =>
        ChatSessionScope.Create(provider, "300", root, user, provider == "mattermost" ? Settings.MattermostServerUrl : null);

    [Theory]
    [InlineData("mattermost")]
    [InlineData("slack")]
    [InlineData("discord")]
    public async Task ClaudeBindingRequiresTheSameProviderRequesterRootAndConnection(string provider)
    {
        var store = new SessionStore(_root);
        var key = Key(provider);
        var session = new LocalClaudeSession(Guid.NewGuid(), _root, Path.Combine(_root, "claude-home"), null, DateTimeOffset.UtcNow)
        { IsInteractiveTerminal = true };
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        Assert.True(await store.TryAttachLocalClaudeAsync(key, Settings, session, expires, _ => LocalClaudeAvailability.Ready));
        var binding = Assert.Single(await store.ListAsync());
        Assert.True(SessionStore.IsLocalClaudeChatBindingValid(binding, key, Settings));
        Assert.False(SessionStore.IsLocalClaudeChatBindingValid(binding, Key(provider, root: "201"), Settings));
        Assert.False(SessionStore.IsLocalClaudeChatBindingValid(binding, Key(provider, user: "101"), Settings));
        Assert.False(SessionStore.IsLocalClaudeChatBindingValid(binding, Key(provider == "slack" ? "discord" : "slack"), Settings));
        var changedConnection = provider switch
        {
            "slack" => Settings with { SlackAppToken = "rotated" },
            "discord" => Settings with { DiscordBotToken = "rotated" },
            _ => Settings with { MattermostToken = "rotated" }
        };
        Assert.False(SessionStore.IsLocalClaudeChatBindingValid(binding, key, changedConnection));
        var dmDisabled = provider switch
        {
            "slack" => Settings with { SlackAllowDirectMessages = false },
            "discord" => Settings with { DiscordAllowDirectMessages = false },
            _ => Settings with { MattermostAllowDirectMessages = false }
        };
        Assert.False(SessionStore.IsLocalClaudeChatBindingValid(binding, key, dmDisabled));
        Assert.Null(binding.FirstApprovalFingerprint);
        Assert.Null(binding.AgentPermissionMode);
    }

    [Theory]
    [InlineData("mattermost")]
    [InlineData("slack")]
    [InlineData("discord")]
    public async Task CodexBindingContinuesTheExactIdWithExistingPermissionsAndSurvivesMultipleTurns(string provider)
    {
        var store = new SessionStore(_root);
        var target = Directory.CreateDirectory(Path.Combine(_root, "child")).FullName;
        var stale = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        var settings = Settings with { AgentMode = "app-server", AgentProvider = AgentProfile.Codex, AgentExecutable = "codex" };
        var key = Key(provider);
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        var session = new LocalCodexSession(Guid.NewGuid(), target, Path.Combine(_root, ".codex"), "Private title", DateTimeOffset.UtcNow);
        Task<LocalCodexAvailability> Ready(BridgeSettings _, LocalCodexSession __, CancellationToken ___)
            => Task.FromResult(LocalCodexAvailability.Ready);
        Assert.False(await store.TryAttachLocalCodexAsync(key, settings, session, expires,
            (_, _, _) => Task.FromResult(LocalCodexAvailability.InUse)));
        Assert.False(await store.TryAttachLocalCodexAsync(key, settings, session, DateTimeOffset.UtcNow, Ready));
        Assert.False(await store.TryAttachLocalCodexAsync(key, settings with { TrustedWorkspaceRoots = stale }, session, expires, Ready));
        Assert.False(await store.TryAttachLocalCodexAsync(Key(provider, user: "101"), settings, session, expires, Ready));
        Assert.True(await store.TryAttachLocalCodexAsync(key, settings, session, expires, Ready));
        Assert.False(await store.TryAttachLocalCodexAsync(Key(provider, root: "201"), settings, session, expires, Ready));
        var attached = Assert.Single(await store.ListAsync());
        Assert.Null(attached.DisplayName);
        Assert.Null(attached.FirstApprovalFingerprint);
        Assert.Null(attached.AgentPermissionMode);
        Assert.Equal(_root, (await store.ApplyWorkspaceAsync(Key(provider, root: "201"), settings)).WorkspaceRoot);
        var fake = new TestAppServer(session);
        var runner = new AppServerSessionRunner(store, fake);
        var tokenChanged = provider switch
        {
            "slack" => settings with { SlackBotToken = "rotated" },
            "discord" => settings with { DiscordBotToken = "rotated" },
            _ => settings with { MattermostToken = "rotated" }
        };
        Assert.False((await runner.RunAsync(key, tokenChanged, "continue")).Success);
        Assert.Equal(0, fake.Count);
        for (var i = 0; i < 2; i++) Assert.True((await runner.RunAsync(key, settings, "continue")).Success);
        Assert.Equal(2, fake.Count);
        Assert.True(SessionStore.IsLocalCodexChatBindingValid(Assert.Single(await store.ListAsync()), key, settings));
    }

    private sealed class TestAppServer(LocalCodexSession selected) : IAppServerRunner
    {
        public int Count { get; private set; }

        public Task<AppServerRunResult> RunAsync(BridgeSettings settings, string prompt, AppServerRunOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal("continue", prompt);
            Assert.Equal("read-only", settings.AgentPermissionMode);
            Assert.Equal(selected.Workspace, settings.WorkspaceRoot);
            Assert.Equal(selected.Id.ToString("D"), options?.SessionId);
            Assert.Equal(selected.Id, options?.LocalCodexResume?.Id);
            Assert.Equal(selected.ConfigDirectory, options?.LocalCodexResume?.ConfigDirectory);
            Count++;
            return Task.FromResult(new AppServerRunResult(new AgentRunResult(true, 0, "", ""), selected.Id.ToString("D"), true));
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

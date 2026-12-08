using System.Security.Cryptography;
using System.Text;
using ChatAgentBridge.Core.ClaudeCode;
using ChatAgentBridge.Core.AppServer;

namespace ChatAgentBridge.Core.Sessions;

public sealed partial class SessionStore
{
    // A distinct marker keeps older CAB builds from resuming a binding without the local guards.
    internal const string LocalClaudeMarker = "claude-local-dm-v1";
    internal const string LocalCodexMarker = "codex-local-dm-v1";
    internal const string LocalQwenMarker = "qwen-local-dm-v1";

    // This is called only by the local PC confirmation, never by a chat command.
    public Task<bool> TryAttachLocalClaudeAsync(SessionKey key, BridgeSettings settings, LocalClaudeSession session,
        DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
        => TryAttachLocalClaudeAsync(key, settings, session, expiresAt, LocalClaudeSessions.Check, cancellationToken);

    internal Task<bool> TryAttachLocalClaudeAsync(SessionKey key, BridgeSettings settings, LocalClaudeSession session,
        DateTimeOffset expiresAt, Func<LocalClaudeSession, LocalClaudeAvailability> check,
        CancellationToken cancellationToken = default)
    {
        if (!session.IsInteractiveTerminal || !CanUseLocalClaudeChat(key, settings))
            return Task.FromResult(false);
        return TryAttachLocalSessionAsync(key, settings, session.Id, session.Workspace, expiresAt,
            _ => Task.FromResult(check(session) == LocalClaudeAvailability.Ready),
            executable => new(key, session.Workspace, executable, LocalClaudeMarker,
                session.Id.ToString("D"), DateTimeOffset.UtcNow, LocalClaudeConfig: session.ConfigDirectory,
                LocalClaudeConnection: LocalChatConnectionStamp(key.Provider, settings)), cancellationToken);
    }

    public Task<bool> TryAttachLocalCodexAsync(SessionKey key, BridgeSettings settings, LocalCodexSession session,
        DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
        => TryAttachLocalCodexAsync(key, settings, session, expiresAt, new LocalCodexSessions().CheckAsync, cancellationToken);

    internal Task<bool> TryAttachLocalCodexAsync(SessionKey key, BridgeSettings settings, LocalCodexSession session,
        DateTimeOffset expiresAt, Func<BridgeSettings, LocalCodexSession, CancellationToken, Task<LocalCodexAvailability>> check,
        CancellationToken cancellationToken = default)
    {
        if (!CanUseLocalCodexChat(key, settings)) return Task.FromResult(false);
        return TryAttachLocalSessionAsync(key, settings, session.Id, session.Workspace, expiresAt,
            async token => await check(settings, session, token).ConfigureAwait(false) == LocalCodexAvailability.Ready,
            executable => new(key, session.Workspace, executable, LocalCodexMarker,
                session.Id.ToString("D"), DateTimeOffset.UtcNow, LocalCodexConfig: session.ConfigDirectory,
                LocalCodexConnection: LocalChatConnectionStamp(key.Provider, settings)), cancellationToken);
    }

    public Task<bool> TryAttachLocalQwenAsync(SessionKey key, BridgeSettings settings, LocalQwenSession session,
        DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
        => TryAttachLocalQwenAsync(key, settings, session, expiresAt, new LocalQwenSessions().CheckAsync, cancellationToken);

    internal Task<bool> TryAttachLocalQwenAsync(SessionKey key, BridgeSettings settings, LocalQwenSession session,
        DateTimeOffset expiresAt, Func<BridgeSettings, LocalQwenSession, CancellationToken, Task<LocalClaudeAvailability>> check,
        CancellationToken cancellationToken = default)
    {
        if (!CanUseLocalQwenChat(key, settings)) return Task.FromResult(false);
        return TryAttachLocalSessionAsync(key, settings, session.Id, session.Workspace, expiresAt,
            async token => await check(settings, session, token).ConfigureAwait(false) == LocalClaudeAvailability.Ready,
            executable => new(key, session.Workspace, executable, LocalQwenMarker,
                session.Id.ToString("D"), DateTimeOffset.UtcNow, LocalQwenTranscript: session.TranscriptPath,
                LocalQwenRuntime: session.RuntimeStamp, LocalQwenConnection: LocalChatConnectionStamp(key.Provider, settings)),
            cancellationToken);
    }

    private Task<bool> TryAttachLocalSessionAsync(SessionKey key, BridgeSettings settings, Guid id, string workspace,
        DateTimeOffset expiresAt, Func<CancellationToken, Task<bool>> isReady, Func<string, SessionBinding> makeBinding,
        CancellationToken cancellationToken)
    {
        if (id == Guid.Empty || DateTimeOffset.UtcNow >= expiresAt || !Directory.Exists(workspace) ||
            !ExecutionPolicy.IsWorkspaceTrusted(settings, workspace)) return Task.FromResult(false);
        var executable = SessionAgentRunner.NormalizeExecutableIdentity(
            AgentProfile.ResolveEffectiveExecutable(settings), workspace);
        return WithSessionLockAsync(key, async token =>
        {
            using var workspaceLease = await AgentWorkspaceGate.AcquireAsync(workspace, token).ConfigureAwait(false);
            if (DateTimeOffset.UtcNow >= expiresAt || !ExecutionPolicy.IsWorkspaceTrusted(settings, workspace) ||
                !await isReady(token).ConfigureAwait(false))
                return false;
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var document = await ReadAsync(token).ConfigureAwait(false);
                if (DateTimeOffset.UtcNow >= expiresAt ||
                    document.Bindings!.Any(item => item.Key == key ||
                        Guid.TryParse(item.SessionId, out var existingId) && existingId == id) ||
                    document.Workspaces!.Any(item => item.Key == key) ||
                    document.Agents?.Any(item => item.Key == key) == true ||
                    document.ArchivedBindings?.Any(item => item.Key == key ||
                        Guid.TryParse(item.SessionId, out var existingId) && existingId == id) == true)
                    return false;

                // No consent for an actual AI turn is carried over by binding the chat.
                var binding = makeBinding(executable);
                ValidateBinding(binding);
                SetSwitchConsent(document, key, null);
                document.Bindings!.Add(binding);
                document.Workspaces!.Add(new WorkspaceOverride(key, workspace));
                await WriteAsync(document, token).ConfigureAwait(false);
                return true;
            }
            finally { _gate.Release(); }
        }, cancellationToken);
    }

    public static bool CanUseLocalClaudeChat(SessionKey key, BridgeSettings settings) =>
        settings.AgentMode == "exec" && AgentProfile.ResolveProvider(settings) == AgentProfile.Claude &&
        CanUseLocalChatScope(key, settings);

    public static bool CanUseLocalCodexChat(SessionKey key, BridgeSettings settings) =>
        settings.AgentMode == "app-server" && AgentProfile.ResolveProvider(settings) == AgentProfile.Codex &&
        CanUseLocalChatScope(key, settings);

    public static bool CanUseLocalSessionChat(SessionKey key, BridgeSettings settings) =>
        CanUseLocalClaudeChat(key, settings) || CanUseLocalCodexChat(key, settings) || CanUseLocalQwenChat(key, settings);

    // The caller must additionally verify the transport's positive one-to-one DM classification.
    private static bool CanUseLocalChatScope(SessionKey key, BridgeSettings settings)
    {
        if (key.UserId is not { Length: > 0 } user || LocalChatCredential(key.Provider, settings) is null ||
            string.IsNullOrWhiteSpace(key.ChannelId) || string.IsNullOrWhiteSpace(key.ThreadId)) return false;
        try
        {
            return ChatAccessPolicy.IsAllowedRequest(settings, key.Provider, user, key.ChannelId, key.ThreadId, isDirectMessage: true) &&
                key == ChatSessionScope.Create(key.Provider, key.ChannelId, key.ThreadId, user,
                    key.Provider == "mattermost" ? settings.MattermostServerUrl : null);
        }
        catch (ArgumentException) { return false; }
    }

    public static bool IsLocalClaudeChatBindingValid(SessionBinding binding, SessionKey key, BridgeSettings settings) =>
        binding.Key == key && binding.AgentArguments == LocalClaudeMarker && binding.LocalClaudeConfig is not null &&
        CanUseLocalClaudeChat(key, settings) && binding.LocalClaudeConnection == LocalChatConnectionStamp(key.Provider, settings);

    public static bool IsLocalCodexChatBindingValid(SessionBinding binding, SessionKey key, BridgeSettings settings) =>
        binding.Key == key && binding.AgentArguments == LocalCodexMarker && binding.LocalCodexConfig is not null &&
        CanUseLocalCodexChat(key, settings) && binding.LocalCodexConnection == LocalChatConnectionStamp(key.Provider, settings);

    private static bool CanUseLocalQwenChat(SessionKey key, BridgeSettings settings) =>
        settings.AgentMode == "exec" && AgentProfile.ResolveProvider(settings) == AgentProfile.Qwen &&
        ExecutionPolicy.NormalizePermissionMode(settings.AgentPermissionMode) == "inherit" && CanUseLocalChatScope(key, settings);

    public static bool IsLocalQwenChatBindingValid(SessionBinding binding, SessionKey key, BridgeSettings settings) =>
        binding.Key == key && binding.AgentArguments == LocalQwenMarker && binding.LocalQwenTranscript is { Length: > 0 } &&
        binding.LocalQwenRuntime is { Length: 64 } runtime && runtime.All(Uri.IsHexDigit) && CanUseLocalQwenChat(key, settings) &&
        binding.LocalQwenConnection == LocalChatConnectionStamp(key.Provider, settings);

    private static string? LocalChatCredential(string provider, BridgeSettings settings) => provider switch
    {
        // Keep the Mattermost stamp stable for previous local candidates.
        "mattermost" when settings.MattermostAllowDirectMessages && !string.IsNullOrWhiteSpace(settings.MattermostToken) =>
            settings.MattermostToken,
        "slack" when settings.SlackAllowDirectMessages && !string.IsNullOrWhiteSpace(settings.SlackBotToken) &&
            !string.IsNullOrWhiteSpace(settings.SlackAppToken) => "slack\0" + settings.SlackBotToken + "\0" + settings.SlackAppToken,
        "discord" when settings.DiscordAllowDirectMessages && !string.IsNullOrWhiteSpace(settings.DiscordBotToken) =>
            "discord\0" + settings.DiscordBotToken,
        _ => null
    };

    internal static string? LocalChatConnectionStamp(string provider, BridgeSettings settings) =>
        LocalChatCredential(provider, settings) is { } credential
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credential))) : null;
}

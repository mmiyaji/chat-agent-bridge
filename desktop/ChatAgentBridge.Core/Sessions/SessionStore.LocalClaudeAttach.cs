using System.Security.Cryptography;
using System.Text;
using ChatAgentBridge.Core.ClaudeCode;
using ChatAgentBridge.Core.AppServer;

namespace ChatAgentBridge.Core.Sessions;

public sealed partial class SessionStore
{
    // A distinct marker keeps older CAB builds from resuming a binding without the local guards.
    internal const string LocalClaudeMarker = "claude-local-dm-v1";

    // This is called only by the local PC confirmation, never by a chat command.
    public Task<bool> TryAttachLocalClaudeAsync(SessionKey key, BridgeSettings settings, LocalClaudeSession session,
        DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
        => TryAttachLocalClaudeAsync(key, settings, session, expiresAt, LocalClaudeSessions.Check, cancellationToken);

    internal Task<bool> TryAttachLocalClaudeAsync(SessionKey key, BridgeSettings settings, LocalClaudeSession session,
        DateTimeOffset expiresAt, Func<LocalClaudeSession, LocalClaudeAvailability> check,
        CancellationToken cancellationToken = default)
    {
        if (!session.IsInteractiveTerminal || !CanUseLocalClaudeChat(key, settings) || !Directory.Exists(session.Workspace) ||
            !ExecutionPolicy.IsWorkspaceTrusted(settings, session.Workspace) ||
            !LocalClaudeSessions.SamePath(settings.WorkspaceRoot, session.Workspace))
            return Task.FromResult(false);
        var executable = SessionAgentRunner.NormalizeExecutableIdentity(
            AgentProfile.ResolveEffectiveExecutable(settings), session.Workspace);
        return WithSessionLockAsync(key, async token =>
        {
            using var workspaceLease = await AgentWorkspaceGate.AcquireAsync(session.Workspace, token).ConfigureAwait(false);
            if (DateTimeOffset.UtcNow >= expiresAt || check(session) != LocalClaudeAvailability.Ready)
                return false;
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var document = await ReadAsync(token).ConfigureAwait(false);
                if (DateTimeOffset.UtcNow >= expiresAt ||
                    document.Bindings!.Any(item => item.Key == key ||
                        Guid.TryParse(item.SessionId, out var id) && id == session.Id) ||
                    document.Workspaces!.Any(item => item.Key == key) ||
                    document.Agents?.Any(item => item.Key == key) == true ||
                    document.ArchivedBindings?.Any(item => item.Key == key ||
                        Guid.TryParse(item.SessionId, out var id) && id == session.Id) == true)
                    return false;

                // No consent for an actual AI turn is carried over by binding the chat.
                var binding = new SessionBinding(key, session.Workspace, executable, LocalClaudeMarker,
                    session.Id.ToString("D"), DateTimeOffset.UtcNow, LocalClaudeConfig: session.ConfigDirectory,
                    LocalClaudeConnection: LocalClaudeConnectionStamp(settings));
                ValidateBinding(binding);
                SetSwitchConsent(document, key, null);
                document.Bindings!.Add(binding);
                document.Workspaces!.Add(new WorkspaceOverride(key, session.Workspace));
                await WriteAsync(document, token).ConfigureAwait(false);
                return true;
            }
            finally { _gate.Release(); }
        }, cancellationToken);
    }

    public static bool CanUseLocalClaudeChat(SessionKey key, BridgeSettings settings) =>
        key.Provider == "mattermost" && key.UserId is { Length: > 0 } user && settings.MattermostAllowDirectMessages &&
        !string.IsNullOrWhiteSpace(settings.MattermostToken) &&
        ChatAccessPolicy.IsAllowedRequest(settings, key.Provider, user, key.ChannelId, key.ThreadId, isDirectMessage: true) &&
        key == ChatSessionScope.Create("mattermost", key.ChannelId, key.ThreadId, user, settings.MattermostServerUrl) &&
        settings.AgentMode == "exec" && AgentProfile.ResolveProvider(settings) == AgentProfile.Claude;

    public static bool IsLocalClaudeChatBindingValid(SessionBinding binding, SessionKey key, BridgeSettings settings) =>
        binding.Key == key && binding.AgentArguments == LocalClaudeMarker && binding.LocalClaudeConfig is not null &&
        binding.LocalClaudeConnection == LocalClaudeConnectionStamp(settings) && CanUseLocalClaudeChat(key, settings);

    internal static string LocalClaudeConnectionStamp(BridgeSettings settings) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.MattermostToken)));
}

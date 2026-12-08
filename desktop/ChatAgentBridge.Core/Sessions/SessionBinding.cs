namespace ChatAgentBridge.Core.Sessions;

public sealed record SessionKey(string Provider, string ChannelId, string ThreadId, string? UserId = null, string? Origin = null);

public sealed record SessionBinding(
    SessionKey Key,
    string WorkspaceRoot,
    string AgentExecutable,
    string AgentArguments,
    string SessionId,
    DateTimeOffset UpdatedAt,
    string? Model = null,
    string? ReasoningEffort = null,
    string? ChatApprovalMode = null,
    string? ChatResultMode = null,
    string? AgentPermissionMode = null,
    string? FirstApprovalFingerprint = null,
    string? DisplayName = null,
    string? NextAgentProvider = null,
    string? FirstApprovalComponents = null,
    string? LocalClaudeConfig = null,
    string? LocalClaudeConnection = null,
    string? LocalCodexConfig = null,
    string? LocalCodexConnection = null)
{
    public bool HasLocalClaudeProvenance() => AgentArguments == SessionStore.LocalClaudeMarker ||
        LocalClaudeConfig is not null || LocalClaudeConnection is not null;

    public bool HasLocalCodexProvenance() => AgentArguments == SessionStore.LocalCodexMarker ||
        LocalCodexConfig is not null || LocalCodexConnection is not null;
}

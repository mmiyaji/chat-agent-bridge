using ChatAgentBridge.Core;
using ChatAgentBridge.Core.Sessions;
using ChatAgentBridge.Transports;
using ChatAgentBridge_Desktop.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ChatAgentBridge_Desktop.Inbox;

internal sealed record LocalClaudeAttachRequest(IChatTransport Transport, BridgeSettings Received, ChatRequest Chat,
    SessionKey Key, DateTimeOffset ExpiresAt);

public sealed partial class ChatInboxViewModel
{
    private LocalClaudeAttachRequest? _localClaudeAttach;
    internal LocalClaudeAttachRequest? LocalClaudeAttach => Volatile.Read(ref _localClaudeAttach);
    internal event Action? LocalClaudeAttachRequested;

    [ObservableProperty]
    public partial bool HasLocalClaudeAttach { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalClaudeAttachError))]
    public partial string LocalClaudeAttachError { get; set; } = "";

    public bool HasLocalClaudeAttachError => LocalClaudeAttachError.Length > 0;

    private async Task QueueLocalClaudeAttachAsync(IChatTransport transport, BridgeSettings received,
        ChatRequest request, CancellationToken token)
    {
        var current = await _store.LoadAsync(token);
        if (!CanHandleControl(transport, received, request, current)) return;
        if (!request.IsDirectMessage || request.GuildId is not null ||
            request.Provider != ProviderOf(transport) || request.Provider is not ("mattermost" or "slack" or "discord"))
        {
            await ReplyToControlAsync(transport, received, request, DesktopText.Get("ClaudeAttachDmOnly"), token);
            return;
        }
        var key = CreateControlScope(request, received);
        var now = DateTimeOffset.UtcNow;
        if (request.MessageId != request.ThreadId)
        {
            await ReplyToControlAsync(transport, received, request, DesktopText.Get("ClaudeAttachTopLevelOnly"), token);
            return;
        }
        if (request.ProviderCreatedAt is not { } createdAt || createdAt > now.AddSeconds(30) ||
            createdAt.AddMinutes(10) <= now)
        {
            await ReplyToControlAsync(transport, received, request, DesktopText.Get("ClaudeAttachExpired"), token);
            return;
        }
        var expiresAt = (createdAt < now ? createdAt : now).AddMinutes(10);
        if (!SessionStore.CanUseLocalSessionChat(key, current))
        {
            var unavailable = AgentProfile.ResolveProvider(current) == AgentProfile.Codex && current.AgentMode != "app-server"
                ? "LocalCodexAttachNeedsAppServer" : "ClaudeAttachUnavailable";
            await ReplyToControlAsync(transport, received, request, DesktopText.Get(unavailable), token);
            return;
        }
        if (_localClaudeAttach is { } old && DateTimeOffset.UtcNow < old.ExpiresAt)
        {
            await ReplyToControlAsync(transport, received, request, DesktopText.Get("ClaudeAttachWaiting"), token);
            return;
        }
        if (await _sessions.FindAsync(key, token) is not null || await _sessions.FindWorkspaceAsync(key, token) is not null)
        {
            await ReplyToControlAsync(transport, received, request, DesktopText.Get("ClaudeAttachExisting"), token);
            return;
        }
        if (_localClaudeAttach is { } active && DateTimeOffset.UtcNow < active.ExpiresAt) return;
        var pending = new LocalClaudeAttachRequest(transport, received, request, key, expiresAt);
        Volatile.Write(ref _localClaudeAttach, pending);
        LocalClaudeAttachError = "";
        HasLocalClaudeAttach = true;
        LocalClaudeAttachRequested?.Invoke();
        _ = ExpireLocalClaudeAttachAsync(pending, _connection?.Token ?? token);
        await AuditLocalClaudeAttachAsync("claude_attach_requested", request, token);
        await ReplyToControlAsync(transport, received, request,
            DesktopText.Get(request.Provider == "discord" ? "LocalSessionAttachQueuedDiscord" : "ClaudeAttachQueued"), token);
    }

    private async Task ExpireLocalClaudeAttachAsync(LocalClaudeAttachRequest pending, CancellationToken token)
    {
        try
        {
            var delay = pending.ExpiresAt - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
        }
        catch (OperationCanceledException) { }
        if (!ReferenceEquals(_localClaudeAttach, pending)) return;
        ClearLocalClaudeAttach(pending);
        if (!token.IsCancellationRequested)
            await AuditLocalClaudeAttachAsync("claude_attach_expired", pending.Chat, token);
    }

    private void ClearLocalClaudeAttach(LocalClaudeAttachRequest pending)
    {
        if (!ReferenceEquals(_localClaudeAttach, pending)) return;
        Volatile.Write(ref _localClaudeAttach, null);
        HasLocalClaudeAttach = false;
        LocalClaudeAttachError = "";
    }

    internal async Task<BridgeSettings?> ResolveLocalClaudeAttachAsync(LocalClaudeAttachRequest pending,
        CancellationToken token) => (await InspectLocalClaudeAttachAsync(pending, token)).Settings;

    internal async Task<(BridgeSettings? Settings, string? ErrorKey)> InspectLocalClaudeAttachAsync(
        LocalClaudeAttachRequest pending, CancellationToken token)
    {
        string? CurrentBlocker() => !ReferenceEquals(_localClaudeAttach, pending) || DateTimeOffset.UtcNow >= pending.ExpiresAt
            ? "ClaudeAttachReviewExpired" : !IsConnectionConfirmed || IsConnectionActionInProgress
                ? "ClaudeAttachReviewConnection" : IsExecuting ? "ClaudeAttachReviewBusy" : null;
        if (CurrentBlocker() is { } early) return (null, early);
        var current = await _store.LoadAsync(token);
        if (CurrentBlocker() is { } late) return (null, late);
        if (!CanHandleControl(pending.Transport, pending.Received, pending.Chat, current) ||
            AgentProfile.ResolveProvider(pending.Received) != AgentProfile.ResolveProvider(current) ||
            pending.Received.AgentMode != current.AgentMode ||
            !SessionStore.CanUseLocalSessionChat(pending.Key, current)) return (null, "ClaudeAttachReviewSettingsChanged");
        if (string.IsNullOrWhiteSpace(current.TrustedWorkspaceRoots) &&
            !ExecutionPolicy.IsWorkspaceTrusted(current, current.WorkspaceRoot)) return (null, "ClaudeAttachReviewWorkspace");
        return (current, null);
    }

    internal Task<bool> ApproveLocalSessionAttachAsync(LocalClaudeAttachRequest pending, LocalSessionChoice choice)
        => ApproveLocalSessionAttachAsync(pending, (current, token) => choice switch
        {
            { Claude: { } claude } => _sessions.TryAttachLocalClaudeAsync(pending.Key, current, claude, pending.ExpiresAt, token),
            { Codex: { } codex } => _sessions.TryAttachLocalCodexAsync(pending.Key, current, codex, pending.ExpiresAt, token),
            { Qwen: { } qwen } => _sessions.TryAttachLocalQwenAsync(pending.Key, current, qwen, pending.ExpiresAt, token),
            _ => Task.FromResult(false)
        });

    private async Task<bool> ApproveLocalSessionAttachAsync(LocalClaudeAttachRequest pending,
        Func<BridgeSettings, CancellationToken, Task<bool>> attach)
    {
        var remaining = pending.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero || _connection is not { } connection) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
        deadline.CancelAfter(remaining);
        var token = deadline.Token;
        var current = await ResolveLocalClaudeAttachAsync(pending, token);
        if (current is null) return false;
        using var operation = _sessions.TryBeginConversationOperation(pending.Key);
        if (operation is null) return false;
        if (!await attach(current, token))
            return false;
        ClearLocalClaudeAttach(pending);
        await AuditLocalClaudeAttachAsync("claude_attach_approved", pending.Chat, connection.Token);
        // A delivery failure does not undo a committed binding; the UI still reports success.
        try
        {
            await ReplyToControlAsync(pending.Transport, pending.Received, pending.Chat,
                DesktopText.Get(pending.Chat.Provider == "discord" ? "LocalSessionAttachConnectedDiscord" : "ClaudeAttachConnected"), connection.Token);
        }
        catch (Exception) { Status = DesktopText.Get("ClaudeAttachConnectedLocally"); }
        return true;
    }

    private async Task AuditLocalClaudeAttachAsync(string kind, ChatRequest request, CancellationToken token)
    {
        // Audit only the action and chat scope, never the local path or session contents.
        try { await AuditAsync(kind, request, null, token); }
        catch (Exception) { }
    }

    internal async Task DeclineLocalClaudeAttachAsync(LocalClaudeAttachRequest pending)
    {
        if (!ReferenceEquals(_localClaudeAttach, pending)) return;
        ClearLocalClaudeAttach(pending);
        await AuditLocalClaudeAttachAsync("claude_attach_declined", pending.Chat, _connection?.Token ?? new CancellationToken(true));
        try
        {
            await ReplyToControlAsync(pending.Transport, pending.Received, pending.Chat,
                DesktopText.Get("ClaudeAttachDeclined"), _connection?.Token ?? new CancellationToken(true));
        }
        catch (Exception) { }
    }
}

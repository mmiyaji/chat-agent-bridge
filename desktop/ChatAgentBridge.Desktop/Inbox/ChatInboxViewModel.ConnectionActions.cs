using ChatAgentBridge.Core;
using ChatAgentBridge.Core.History;
using ChatAgentBridge.Transports;
using ChatAgentBridge_Desktop.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatAgentBridge_Desktop.Inbox;

public sealed partial class ChatInboxViewModel
{
    private readonly Func<string, Task<IChatTransport>> _connectionTransportFactory;
    private readonly CancellationTokenSource _connectionActionsLifetime = new();
    private string? _lastConnectionProvider;
    private Task? _disconnectTask;
    private string? _pendingSettingsReconnect;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectMattermostCommand), nameof(ConnectSlackCommand), nameof(ConnectDiscordCommand), nameof(DisconnectCommand), nameof(ReconnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand), nameof(RejectCommand), nameof(SendResultCommand), nameof(SendAttachmentsCommand))]
    public partial bool IsConnectionActionInProgress { get; set; }

    public Func<CancellationToken, Task<bool>>? ConfirmReconnectAsync { get; set; }

    internal void ReportConnectionError(string messageKey)
    {
        Status = DesktopText.Get(messageKey);
        HasTransportError = true;
    }

    private void ReportPermissionsLoadError()
    {
        _pendingSettingsReconnect = null;
        SetConnectReadiness(null);
        Volatile.Write(ref _accessSettings, null);
        RequestExecutionCancellation(CancellationReasons.SettingsUnavailable);
        foreach (var item in Requests)
        {
            if (item.State == "承認待ち") item.State = "許可設定を確認できず実行不可";
            item.ResultText = "";
        }
        HasPermissionsLoadError = true;
    }

    public bool RequiresConnectionChangeConfirmation(BridgeSettings draft) =>
        IsConnected && Requests.Count > 0 && _connectionSettings is { } connected &&
        ConnectionProvider is { } provider && !ChatConnectionPolicy.Matches(provider, draft, connected);

    public string ReconnectLabel => DesktopText.Get("InboxReconnectLabel");
    public string ReconnectHint => IsExecuting ? DesktopText.Get("InboxReconnectBusyHint") :
        _lastConnectionProvider is null ? DesktopText.Get("InboxReconnectInitialHint") :
        !IsProviderReady(_lastConnectionProvider) ? DesktopText.Get("InboxReconnectSetupHint") :
        DesktopText.Get("InboxReconnectHint", _lastConnectionProvider switch
        {
            "mattermost" => "Mattermost", "slack" => "Slack", "discord" => "Discord", _ => ""
        });

    private bool CanDisconnect() => !_closing && IsConnected && !IsConnectionActionInProgress;
    private bool CanReconnect() => !_closing && !IsExecuting && !IsConnectionActionInProgress &&
        _lastConnectionProvider is { } provider && IsProviderReady(provider) && (!IsConnected || _connection is not null);

    private Task DisconnectCoreAsync() => _disconnectTask is { IsCompleted: false } pending
        ? pending : _disconnectTask = DisconnectTransportAsync();

    partial void OnIsConnectionActionInProgressChanged(bool value)
    {
        NotifyConnectionHeader();
        OnPropertyChanged(nameof(ConnectionLabel));
        OnPropertyChanged(nameof(ConnectionTone));
        OnPropertyChanged(nameof(ReconnectHint));
        if (!value && !_closing) _ = ProcessPendingPoliciesAsync();
        if (!value) _ = TryReconnectAfterSettingsChangeAsync();
    }

    private async Task ConnectProviderAsync(string provider)
    {
        if (!CanConnect(provider)) return;
        IsConnectionActionInProgress = true;
        try
        {
            // Provider-specific Connect buttons can also replace an old inbox after disconnection.
            if (Requests.Count > 0 && (ConfirmReconnectAsync is null ||
                !await ConfirmReconnectAsync(_connectionActionsLifetime.Token))) return;
            if (_closing || IsExecuting || IsConnected) return;
            _lastConnectionProvider = provider;
            NotifyConnectionHeader();
            OnPropertyChanged(nameof(ReconnectHint));
            await CreateAndConnectAsync(provider);
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception)
        {
            if (!_closing) ReportConnectionError("InboxConnectionFailed");
        }
        finally { IsConnectionActionInProgress = false; }
    }

    private async Task CreateAndConnectAsync(string provider)
    {
        var transport = await _connectionTransportFactory(provider);
        if (_closing) { await transport.DisposeAsync(); return; }
        await ConnectAsync(transport);
    }

    [RelayCommand(CanExecute = nameof(CanReconnect))]
    private async Task ReconnectAsync()
    {
        if (!CanReconnect()) return;
        var provider = _lastConnectionProvider!;
        var previousConnection = _connection;
        IsConnectionActionInProgress = true;
        try
        {
            // Old request actions are intentionally not carried into a new
            // transport. Include completed rows so unsent results/files cannot
            // silently lose their send action during a manual reconnect.
            if (Requests.Count > 0 && (ConfirmReconnectAsync is null ||
                !await ConfirmReconnectAsync(_connectionActionsLifetime.Token))) return;
            // Another path (settings revocation or shutdown) may have ended the
            // connection while the confirmation was open. Never replace newer state.
            if (_closing || IsExecuting || provider != _lastConnectionProvider ||
                !ReferenceEquals(previousConnection, _connection)) return;
            await DisconnectCoreAsync();
            if (_closing || IsExecuting) return;
            await CreateAndConnectAsync(provider);
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception)
        {
            if (!_closing) ReportConnectionError("InboxReconnectFailed");
        }
        finally { IsConnectionActionInProgress = false; }
    }

    /// <summary>
    /// After a saved chat setting closed the old connection for safety, connect again with the new settings. Waits for a
    /// running request to finish winding down; skipped if the user connected in the meantime.
    /// </summary>
    private async Task TryReconnectAfterSettingsChangeAsync()
    {
        if (_pendingSettingsReconnect is not { } provider) return;
        if (_closing || IsConnected) { _pendingSettingsReconnect = null; return; }
        // New settings that cannot connect (cleared token, other provider) wait for the user instead.
        if (!IsProviderReady(provider)) { _pendingSettingsReconnect = null; return; }
        if (!CanConnect(provider)) return;
        // Preserve old rows until the user explicitly accepts their removal.
        if (Requests.Count > 0)
        {
            _pendingSettingsReconnect = null;
            Status = DesktopText.Get("InboxReconnectPendingRequests");
            return;
        }
        _pendingSettingsReconnect = null;
        Status = DesktopText.Get("InboxReconnectingAfterSettingsChange");
        await ConnectProviderAsync(provider);
        if (!_closing && IsConnected) Status = DesktopText.Get("InboxReconnectedAfterSettingsChange");
    }
}

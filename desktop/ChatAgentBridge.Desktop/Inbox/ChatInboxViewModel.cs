using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using ChatAgentBridge.Core;
using ChatAgentBridge.Core.History;
using ChatAgentBridge.Core.AppServer;
using ChatAgentBridge.Core.Sessions;
using ChatAgentBridge_Desktop.Localization;
using ChatAgentBridge.Transports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatAgentBridge_Desktop.Inbox;

internal readonly record struct InboxShutdownSummary(
    int AgentProcessing, int WaitingForUserAnswer, int WaitingForApproval, int QueuedFollowUps)
{
    public int Total => AgentProcessing + WaitingForUserAnswer + WaitingForApproval + QueuedFollowUps;
}

public sealed partial class InboxItem(ChatRequest request, IChatTransport transport, BridgeSettings settings) : ObservableObject
{
    public ChatRequest Request { get; } = request;
    public IChatTransport Transport { get; } = transport;
    public BridgeSettings Settings { get; } = settings;
    public BridgeSettings? EffectiveSettings { get; set; }
    [ObservableProperty] internal partial BridgeSettings? ApprovalPreviewSettings { get; set; }
    [ObservableProperty] internal partial bool IsApprovalPreviewUnavailable { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Source)), NotifyPropertyChangedFor(nameof(UserIdentity))]
    public partial string? UserName { get; set; } = request.UserDisplayName;
    public string UserIdentity => Presentation.UserIdentityText.Format(UserName, Request.UserId);
    public string Source => $"{Request.Provider} / {Request.ChannelId} / {UserIdentity}";
    public string Prompt => Request.Text;
    // ChatRequest and the session scope inputs are immutable for an inbox item.
    // Keep the serialized grouping key so state/workspace changes do not rebuild it.
    internal string ConversationKey { get; } = System.Text.Json.JsonSerializer.Serialize(ChatSessionScope.Create(
        request.Provider, request.ChannelId, request.ThreadId, request.UserId,
        request.Provider == "mattermost" ? settings.MattermostServerUrl : null));
    internal string ListPrompt { get; } = InboxListPrompt.Get(request.Text);
    public DateTimeOffset ReceivedAt { get; } = DateTimeOffset.Now;
    [ObservableProperty] public partial string Workspace { get; set; } = settings.WorkspaceRoot;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowExecutionResult))]
    public partial string State { get; set; } = "承認待ち";
    public bool ShowExecutionResult => State is not ("承認待ち" or "実行中" or "自動実行を準備");
    public string StateDisplay => State switch
    {
        "承認待ち" => DesktopText.Get("ApprovalPending"),
        "実行中" => DesktopText.Get("ApprovalRunning"),
        "完了" => DesktopText.Get("ApprovalCompleted"),
        "キャンセル" => DesktopText.Get("ApprovalCancelled"),
        "拒否" => DesktopText.Get("ApprovalRejected"),
        "実行／記録エラー" => DesktopText.Get("ApprovalExecutionError"),
        "許可取り消し・実行不可" => DesktopText.Get("ApprovalCancelledPermission"),
        "許可設定を確認できず実行不可" => DesktopText.Get("ApprovalPermissionUnavailable"),
        "自動実行を準備" => DesktopText.Get("ApprovalPreparing"),
        "接続終了・再受信が必要" => DesktopText.Get("ApprovalConnectionEnded"),
        "作業先変更・再投稿が必要" => DesktopText.Get("ApprovalWorkspaceNeedsResubmit"),
        "フォルダー変更済み" => DesktopText.Get("ApprovalWorkspaceChanged"),
        "フォルダー変更不可" => DesktopText.Get("ApprovalWorkspaceChangeFailed"),
        "エージェント変更済み" => DesktopText.Get("AgentSwitchCompleted"),
        "エージェント変更不可" => DesktopText.Get("AgentSwitchFailed"),
        "エージェント変更・再投稿が必要" => DesktopText.Get("AgentSwitchResubmit"),
        "添付受信エラー" => DesktopText.Get("IncomingFilesFailedTitle"),
        "実行中へ追加" => DesktopText.Get("FollowUpApplied"),
        "追加指示の受領待ち" => DesktopText.Get("FollowUpPending"),
        "追加指示の反映未確認" => DesktopText.Get("FollowUpUncertain"),
        _ when State.StartsWith("失敗 (", StringComparison.Ordinal) => DesktopText.Get("ApprovalFailed", State[4..^1]),
        _ => State
    };
    partial void OnStateChanged(string value)
    {
        OnPropertyChanged(nameof(StateDisplay));
        OnPropertyChanged(nameof(StateTone));
        OnPropertyChanged(nameof(RequestLabel));
    }
    public string RequestLabel => $"{ReceivedAt:t} · {StateDisplay} · {Prompt.Replace('\r', ' ').Replace('\n', ' ')[..Math.Min(Prompt.Length, 80)]}";
    [ObservableProperty] public partial string SessionLabel { get; set; } = DesktopText.Get("InboxSessionPreflight");
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowShareResultAction))]
    public partial string ResultText { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ResultBodyDelivery), nameof(ShareResultLabel))]
    public partial bool IsResultBodySent { get; set; }
    [ObservableProperty] public partial string FullOutput { get; set; } = DesktopText.Get("InboxOutputIntro");
    [ObservableProperty] public partial string Usage { get; set; } = DesktopText.Get("UsageAfterExecution");
    public ExecutionUi.LiveOutputViewModel LiveOutput { get; } = new();
    public Guid? ExecutionId { get; set; }
    public string? ExecutionPolicyFingerprint { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ResultBodyDelivery), nameof(ShowShareResultAction), nameof(ShowAttachmentsAction))]
    public partial bool AllowsResultSharing { get; set; } = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowAttachmentsAction))]
    public partial IReadOnlyList<FileAttachmentCandidate> AttachmentCandidates { get; set; } = [];
    public string ShareResultLabel => DesktopText.Get(IsResultBodySent ? "InboxResendResult" : "InboxShareResult");
    public bool ShowShareResultAction => AllowsResultSharing && ResultText.Length > 0;
    public bool ShowAttachmentsAction => AllowsResultSharing && AttachmentCandidates.Count > 0;
    public string ResultBodyDelivery => DesktopText.Get(IsResultBodySent ? "InboxResultBodySent"
        : AllowsResultSharing ? "InboxResultBodyPending" : "NoSharing");
    public BridgeSettings? AttachmentSettingsAtStart { get; set; }
    public string? AttachmentSessionId { get; set; }
    public bool AttachmentScanComplete { get; set; }
    /// <summary>Existing files the agent named with CAB-ATTACH lines; checked against the attachment scope after the run.</summary>
    public IReadOnlyList<string> AttachmentNamedFiles { get; set; } = [];
    [ObservableProperty] public partial string AttachmentStatus { get; set; } = "";
    public ChatProgressReporter? Progress { get; set; }
    public Task ReceiptNotification { get; set; } = Task.CompletedTask;
    internal string FollowUpSummary { get; set; } = "";
    internal List<Task> FollowUpConfirmations { get; } = [];
    internal List<InboxItem> FollowUpInputs { get; } = [];
    internal CancellationTokenSource? FollowUpFeedbackDeadline { get; set; }
}

public sealed partial class InboxConversation(string key) : ObservableObject
{
    public string Key { get; } = key;
    internal InboxConversationSnapshot? Snapshot { get; set; }
    internal int PreviousRequestCount { get; set; }
    public string Workspace => Snapshot?.WorkspaceRoot ?? "";
    public DateTimeOffset LastActivity => Requests.LastOrDefault()?.ReceivedAt ?? Snapshot?.UpdatedAt ?? default;
    public ObservableCollection<InboxItem> Requests { get; } = [];
    [ObservableProperty] public partial string Identity { get; set; } = "";
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Location { get; set; } = "";
    [ObservableProperty] public partial string LatestPrompt { get; set; } = "";
    [ObservableProperty] public partial string StateSummary { get; set; } = "";
    [ObservableProperty] public partial string Activity { get; set; } = "";
    [ObservableProperty] public partial int RequestCount { get; set; }
    public string RequestCountLabel => DesktopText.Get(RequestCount == 1 ? "InboxOneRequest" : "InboxRequestCount", RequestCount);
    public override string ToString() => $"{Title} · {StateSummary} · {RequestCountLabel} · {Location}";
    partial void OnRequestCountChanged(int value)
    {
        OnPropertyChanged(nameof(RequestCountLabel));
        OnPropertyChanged(nameof(HasSeveralRequests));
    }
}

public sealed partial class ChatInboxViewModel : ObservableObject
{
    private const int MaxDisplayedOutputCharacters = 64_000;
    private readonly SettingsStore _store = new();
    private readonly SessionStore _sessions = new();
    private readonly SessionAgentRunner _runner;
    private readonly AppServerSessionRunner _serverRunner;
    private readonly ChatApprovalBroker _approvalBroker = new();
    private readonly ExecutionHistoryStore _history = new();
    private readonly AuditStore _audit = new();
    private readonly HashSet<InboxItem> _approvalReasonsLogged = new(ReferenceEqualityComparer.Instance);
    private CancellationTokenSource? _connection;
    private CancellationTokenSource? _execution;
    private string? _executionCancellationReason;
    // The connection token the running execution is linked to; its cancellation also stops the execution.
    private CancellationToken _executionConnectionToken;
    private string _notificationApprovalMethod = AuditCodes.ApprovedByNotification;
    private string _disconnectDetail = AuditCodes.DisconnectedByUser;
    private Task? _receiveTask;
    private IChatTransport? _transport;
    private BridgeSettings? _accessSettings;
    private BridgeSettings? _connectionSettings;
    internal BridgeSettings? ActiveConnectionSettings => _connectionSettings;
    private readonly SemaphoreSlim _accessRefreshGate = new(1, 1);
    private InboxItem? _activeItem;
    private Task _connectionNotice = Task.CompletedTask;
    private bool _disconnecting;
    private bool _closing;
    private bool _searchUpdateImmediate;
    private CancellationTokenSource? _searchDebounce;
    private string _appliedSearchText = "";
    private bool _conversationRefreshQueued;
    private bool _conversationRefreshAll;
    private readonly HashSet<string> _pendingConversationRefreshKeys = [];
    private bool _hasRuntimeStatus;
    private InboxItem? _notificationApprovedItem;
    private InboxItem? _automaticallyApprovedItem;
    private bool _processingPolicies;
    private int _approvalPreviewRevision;
    private readonly HashSet<InboxItem> _notifiedRequests = [];
    private readonly HashSet<InboxItem> _automaticallyAttempted = [];
    private readonly Dictionary<InboxItem, PropertyChangedEventHandler> _requestHandlers = [];
    private int _droppedCount;
    private readonly ExecutionUi.LiveOutputViewModel _emptyLiveOutput = new();
    public ExecutionUi.LiveOutputViewModel SelectedLiveOutput => Selected?.LiveOutput ?? _emptyLiveOutput;

    public ObservableCollection<InboxItem> Requests { get; } = [];
    internal InboxShutdownSummary GetShutdownSummary()
    {
        var processing = 0;
        var waitingForAnswer = 0;
        var waitingForApproval = 0;
        var queuedFollowUps = 0;

        foreach (var item in Requests)
        {
            switch (item.State)
            {
                case "実行中":
                    if (_waitingForInput.ContainsKey(item)) waitingForAnswer++;
                    else processing++;
                    break;
                case "承認待ち":
                case "自動実行を準備":
                    waitingForApproval++;
                    break;
                case "追加指示の受領待ち":
                    queuedFollowUps++;
                    break;
            }
        }

        return new(processing, waitingForAnswer, waitingForApproval, queuedFollowUps);
    }

    /// <summary>Requests waiting for a decision on this PC; the sidebar shows the count on the Chat item.</summary>
    public int PendingApprovalCount => Requests.Count(item => item.State == "承認待ち");
    public bool HasKeepAwakeWork => IsExecuting || Requests.Any(item => item.State is "承認待ち" or "実行中" or "自動実行を準備" or "追加指示の受領待ち");
    public BatchObservableCollection<InboxConversation> Conversations { get; } = [];
    public event Action<InboxItem>? RequestReceived;
    public event Action? ConnectionEnded;
    [ObservableProperty] public partial string NotificationStatus { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ConnectionErrorMessage), nameof(ConnectionSummaryStatus))]
    public partial string Status { get; set; } = DesktopText.Get("InboxDisconnected");
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOverflowNotice))] public partial string OverflowNotice { get; set; } = "";
    public bool HasOverflowNotice => !string.IsNullOrWhiteSpace(OverflowNotice);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProgressNotice))]
    public partial string ProgressNotice { get; set; } = "";
    public bool HasProgressNotice => !string.IsNullOrWhiteSpace(ProgressNotice);
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ConnectMattermostCommand)), NotifyCanExecuteChangedFor(nameof(ConnectSlackCommand)), NotifyCanExecuteChangedFor(nameof(ConnectDiscordCommand)), NotifyCanExecuteChangedFor(nameof(DisconnectCommand)), NotifyCanExecuteChangedFor(nameof(ReconnectCommand)), NotifyCanExecuteChangedFor(nameof(SendResultCommand)), NotifyCanExecuteChangedFor(nameof(SendAttachmentsCommand))]
    public partial bool IsConnected { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApproveCommand)), NotifyCanExecuteChangedFor(nameof(RejectCommand)), NotifyCanExecuteChangedFor(nameof(SendResultCommand)), NotifyCanExecuteChangedFor(nameof(SendAttachmentsCommand))]
    public partial bool IsConnectionConfirmed { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasConnectionError))]
    private partial bool HasTransportError { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasConnectionError), nameof(ConnectionErrorMessage))]
    private partial bool HasPermissionsLoadError { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasConnectionError), nameof(ConnectionErrorMessage),
        nameof(ConnectionErrorActionLabel), nameof(ConnectionSummaryStatus), nameof(ShowConnectionSummaryStatus))]
    public partial bool HasWorkspaceError { get; private set; }
    public bool HasConnectionError => HasWorkspaceError || HasTransportError || HasPermissionsLoadError;
    public bool ShowConnectionErrorNotice => !IsInitialConversationLoading && HasConnectionError;
    public bool ShowWorkspaceRepairOnly => !IsInitialConversationLoading && HasWorkspaceError && !IsConnected && Conversations.Count == 0;
    public string ConnectionErrorMessage => HasWorkspaceError ? DesktopText.Get("InboxWorkspaceInvalid") :
        HasPermissionsLoadError ? DesktopText.Get("InboxPermissionsUnavailable") : Status;
    public string ConnectionErrorActionLabel => HasWorkspaceError ? DesktopText.Get("InboxChooseWorkingFolder") : MrtText.Get("InboxOpenConnectionSettings.Content");
    public bool ShowConnectionSummaryStatus => !HasWorkspaceError &&
        (!HasAnyChatProviderReady || _hasRuntimeStatus || IsConnected);
    public string ConnectionSummaryStatus => ShowConnectionSummaryStatus ? Status : "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasKeepAwakeWork)), NotifyCanExecuteChangedFor(nameof(ApproveCommand)), NotifyCanExecuteChangedFor(nameof(RejectCommand)), NotifyCanExecuteChangedFor(nameof(CancelCommand)), NotifyCanExecuteChangedFor(nameof(SendResultCommand)), NotifyCanExecuteChangedFor(nameof(SendAttachmentsCommand))]
    public partial bool IsExecuting { get; set; }
    partial void OnIsExecutingChanged(bool value)
    {
        NotifyConnectionHeader();
        if (!value) _ = TryReconnectAfterSettingsChangeAsync();
        ReconnectCommand.NotifyCanExecuteChanged();
        ConnectMattermostCommand.NotifyCanExecuteChanged();
        ConnectSlackCommand.NotifyCanExecuteChanged();
        ConnectDiscordCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ReconnectHint));
        OnPropertyChanged(nameof(IsSelectedActiveExecution));
        SendAttachmentsCommand.NotifyCanExecuteChanged();
        NotifyActiveRequestProperties();
        if (!value) _ = ProcessPendingPoliciesAsync();
    }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApproveCommand)), NotifyCanExecuteChangedFor(nameof(RejectCommand)), NotifyCanExecuteChangedFor(nameof(SendResultCommand)), NotifyCanExecuteChangedFor(nameof(SendAttachmentsCommand))]
    public partial InboxItem? Selected { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApproveCommand)), NotifyCanExecuteChangedFor(nameof(RejectCommand)), NotifyCanExecuteChangedFor(nameof(CancelCommand)), NotifyCanExecuteChangedFor(nameof(SendResultCommand)), NotifyCanExecuteChangedFor(nameof(SendAttachmentsCommand))]
    public partial InboxConversation? SelectedConversation { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial string StateFilter { get; set; } = "all";
    [ObservableProperty] public partial bool IsDetailOpen { get; set; }
    [ObservableProperty] public partial bool IsWideLayout { get; set; } = true;
    public BatchObservableCollection<InboxConversation> VisibleConversations { get; } = [];
    public BatchObservableCollection<InboxConversation> SearchSuggestions { get; } = [];
    public IEnumerable<InboxItem> ConversationRequests => SelectedConversation?.Requests ?? [];
    public string SelectedOutput => Selected?.FullOutput ?? DesktopText.Get("InboxSelectConversation");
    public string SelectedUsage => Selected?.Usage ?? DesktopText.Get("UsageAfterExecution");
    public string ConversationCountLabel => DesktopText.Get(VisibleConversations.Count == 1 ? "InboxOneConversation" : "InboxConversationCount", VisibleConversations.Count);
    public string SelectedRequestCountLabel => DesktopText.Get(SelectedConversation?.Requests.Count == 1 ? "InboxOneRequest" : "InboxRequestCount", SelectedConversation?.Requests.Count ?? 0);
    public bool HasSelectedConversation => SelectedConversation is not null;
    public bool IsSelectedPending => Selected?.State == "承認待ち";
    public bool HasSelectedResult => Selected is { ResultText.Length: > 0 };
    public bool ShowPendingApprovalNotice => PendingApprovalCount > 0 && !IsSelectedPending;
    public string PendingApprovalMessage => DesktopText.Get("InboxPendingApprovalMessage", PendingApprovalCount);
    public bool IsSelectedActiveExecution => IsExecuting && Selected is not null && ReferenceEquals(Selected, _activeItem);
    public string SelectedApprovalPolicyHelp => GetSelectedPolicyHelp("InboxApprovalPolicyHelp", "ChatApprovalMode");
    public string SelectedResultPolicyHelp => GetSelectedPolicyHelp("InboxResultPolicyHelp", "ChatResultMode");
    public string SelectedAttachmentPolicyHelp => GetSelectedPolicyHelp("InboxAttachmentPolicyHelp", "FileAttachmentApprovalMode");
    public bool HasVisibleConversations => VisibleConversations.Count > 0;
    public bool HasConversationFilters => !string.IsNullOrWhiteSpace(SearchText) || StateFilter != "all";
    public bool ShowEmptyConversationList => !IsInitialConversationLoading && !HasVisibleConversations &&
        !HasConnectionError && !HasConversationPersistenceWarning;
    public string EmptyConversationHeading => DesktopText.Get(HasConversationFilters
        ? "InboxEmptyFilteredHeading"
        : !IsConnected ? "InboxEmptyOfflineHeading"
        : !IsConnectionConfirmed ? "InboxEmptyConnectingHeading"
        : "InboxEmptyWaitingHeading");
    public string EmptyConversationDescription => DesktopText.Get(HasConversationFilters
        ? "InboxEmptyFilteredDescription"
        : !IsConnected ? "InboxEmptyOfflineDescription"
        : !IsConnectionConfirmed ? "InboxEmptyConnectingDescription"
        : "InboxEmptyWaitingDescription");
    public string EmptyDetailHeading => DesktopText.Get("InboxEmptyDetailHeading");
    public string EmptyDetailDescription => DesktopText.Get("InboxEmptyDetailDescription");
    public string ClearConversationFiltersLabel => DesktopText.Get("InboxClearFiltersLabel");
    public bool HasOtherRequestRunning => IsExecuting && _activeItem is { LiveOutput.IsActive: true } active && !ReferenceEquals(Selected, active);
    public string ActiveRequestBannerText
    {
        get
        {
            if (_activeItem is not { } active) return "";
            var provider = active.Request.Provider switch { "mattermost" => "Mattermost", "slack" => "Slack", "discord" => "Discord", _ => active.Request.Provider };
            var conversation = Conversations.FirstOrDefault(item => item.Requests.Contains(active));
            var identity = conversation?.Title ?? $"{provider} · {active.UserIdentity}";
            var prompt = active.Prompt.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (prompt.Length > 90) prompt = prompt[..90] + "…";
            return DesktopText.Get("InboxActiveRequestBanner", identity, prompt);
        }
    }

    private void NotifyActiveRequestProperties()
    {
        OnPropertyChanged(nameof(IsSelectedActiveExecution));
        OnPropertyChanged(nameof(HasOtherRequestRunning));
        OnPropertyChanged(nameof(ActiveRequestBannerText));
        ReturnToActiveRequestCommand.NotifyCanExecuteChanged();
    }
    public string EmptyListMessage => DesktopText.Get(Requests.Count == 0 ? "InboxWaitingForRequests" : "InboxNoMatches");
    partial void OnSelectedChanged(InboxItem? value)
    {
        OnPropertyChanged(nameof(HasSelectedResult));
        OnPropertyChanged(nameof(ShowPendingApprovalNotice));
        OnPropertyChanged(nameof(IsSelectedPending));
        OnPropertyChanged(nameof(IsSelectedActiveExecution));
        NotifySelectedPolicyPresentation();
        NotifyRestoredSelection();
        OnPropertyChanged(nameof(SelectedLiveOutput));
        OnPropertyChanged(nameof(SelectedAttachmentStatus));
        OnPropertyChanged(nameof(HasSelectedAttachmentStatus));
        SendAttachmentsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SelectedOutput));
        OnPropertyChanged(nameof(SelectedUsage));
        NotifyActiveRequestProperties();
        ApproveCommand.NotifyCanExecuteChanged(); RejectCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged(); SendResultCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedConversationChanged(InboxConversation? value)
    {
        _ = EnsureAvatarAsync(value);
        OnPropertyChanged(nameof(ConversationRequests));
        OnPropertyChanged(nameof(SelectedRequestCountLabel));
        OnPropertyChanged(nameof(ShowRequestPicker));
        OnPropertyChanged(nameof(HasSelectedConversation));
        NotifyRestoredSelection();
        if (value is not null && (Selected is null || !value.Requests.Contains(Selected))) Selected = PreferredRequest(value);
        ApproveCommand.NotifyCanExecuteChanged(); RejectCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged(); SendResultCommand.NotifyCanExecuteChanged();
    }
    partial void OnSearchTextChanged(string value)
    {
        _searchDebounce?.Cancel();
        _searchDebounce?.Dispose();
        _searchDebounce = null;
        if (_closing) return;
        if (_searchUpdateImmediate)
        {
            ApplySearchText(value);
            return;
        }
        var debounce = _searchDebounce = new CancellationTokenSource();
        _ = ApplySearchTextAfterDelayAsync(value, debounce);
    }
    partial void OnStateFilterChanged(string value)
    {
        RefreshVisibleConversations();
        RefreshSearchSuggestions(_appliedSearchText);
    }
    private bool CanCancel() => IsExecuting && Selected is not null && ReferenceEquals(Selected, _activeItem) && _execution is { IsCancellationRequested: false };
    private bool CanReturnToActiveRequest() => HasOtherRequestRunning;

    [RelayCommand(CanExecute = nameof(CanReturnToActiveRequest))]
    private void ReturnToActiveRequest()
    {
        if (CanReturnToActiveRequest() && _activeItem is { } active)
            RevealRequest(active);
    }

    [RelayCommand]
    private void ClearConversationFilters()
    {
        ApplySearchTextImmediately(string.Empty);
        StateFilter = "all";
    }

    // Opening a pending request only reveals it; approval always remains explicit.
    [RelayCommand]
    private void OpenPendingApproval()
    {
        if (NewestPendingApproval() is { } item) RevealRequest(item);
    }

    private InboxItem? NewestPendingApproval() =>
        Requests.Where(request => request.State == "承認待ち").MaxBy(request => request.ReceivedAt);

    /// <summary>On opening the tab, shows the newest request waiting for approval unless the user already picked a conversation.</summary>
    public void RevealNewestPendingIfIdle()
    {
        if (SelectedConversation is null && NewestPendingApproval() is { } item) RevealRequest(item);
    }

    private void NotifyPendingApprovalPresentation()
    {
        OnPropertyChanged(nameof(PendingApprovalCount));
        OnPropertyChanged(nameof(ShowPendingApprovalNotice));
        OnPropertyChanged(nameof(PendingApprovalMessage));
    }

    public void OpenConversation(InboxConversation? conversation)
    {
        if (conversation is null) return;
        SelectedConversation = conversation;
        if (Selected is null || !conversation.Requests.Contains(Selected)) Selected = PreferredRequest(conversation);
        IsDetailOpen = true;
    }
    public void BackToConversations() => IsDetailOpen = false;
    private static InboxItem? PreferredRequest(InboxConversation conversation) =>
        conversation.Requests.FirstOrDefault(item => item.State == "実行中") ??
        conversation.Requests.FirstOrDefault(item => item.State == "承認待ち") ?? conversation.Requests.LastOrDefault();
    public void SelectRequest(InboxItem? item)
    {
        if (item is null) return;
        // A notification or an automatic policy can select a request in the same
        // UI turn in which it was received, before the queued list refresh runs.
        FlushConversationRefresh();
        Selected = item;
        SelectedConversation = Conversations.FirstOrDefault(conversation => conversation.Requests.Contains(item));
    }
    public void RevealRequest(InboxItem? item)
    {
        ApplySearchTextImmediately("");
        StateFilter = "all";
        SelectRequest(item);
        IsDetailOpen = true;
    }
    private async Task ApplySearchTextAfterDelayAsync(string value, CancellationTokenSource debounce)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), debounce.Token);
            App.DispatcherQueue.TryEnqueue(() =>
            {
                if (!_closing && ReferenceEquals(_searchDebounce, debounce) && SearchText == value)
                    ApplySearchText(value);
            });
        }
        catch (OperationCanceledException) { }
    }

    private void ApplySearchText(string value)
    {
        _appliedSearchText = value;
        RefreshVisibleConversations();
        RefreshSearchSuggestions(value);
        SearchApplied?.Invoke();
    }

    public event Action? SearchApplied;

    private void ApplySearchTextImmediately(string value)
    {
        _searchDebounce?.Cancel();
        _searchDebounce?.Dispose();
        _searchDebounce = null;
        _searchUpdateImmediate = true;
        try { SearchText = value; }
        finally { _searchUpdateImmediate = false; }
        if (_appliedSearchText != value) ApplySearchText(value);
    }
    private bool MatchesFilter(InboxConversation conversation)
    {
        var latest = conversation.Requests.LastOrDefault();
        if (latest is null)
        {
            if (StateFilter is "pending" or "active") return false;
            var restoredQuery = _appliedSearchText.Trim();
            return restoredQuery.Length == 0 || $"{conversation.Title} {conversation.Location} {conversation.Identity} {conversation.ListTitle} {conversation.Workspace}"
                .Contains(restoredQuery, StringComparison.CurrentCultureIgnoreCase);
        }
        if (StateFilter == "pending" && !conversation.Requests.Any(item => item.State == "承認待ち")) return false;
        if (StateFilter == "active" && !conversation.Requests.Any(item => item.State is "実行中" or "追加指示の受領待ち")) return false;
        if (StateFilter == "completed" && !conversation.Requests.Any(item => item.State is not ("承認待ち" or "実行中" or "自動実行を準備" or "追加指示の受領待ち"))) return false;
        var query = _appliedSearchText.Trim();
        return query.Length == 0 || conversation.Identity.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            conversation.ListTitle.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            conversation.Requests.Any(item => item.Prompt.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                item.Workspace.Contains(query, StringComparison.CurrentCultureIgnoreCase));
    }
    public void RefreshSearchSuggestions(string? query)
    {
        var normalized = query?.Trim() ?? "";
        InboxConversation[] wanted = normalized.Length == 0 ? [] : Conversations.Where(MatchesStateFilter)
            .Where(item => item.MatchesSearchMetadata(normalized))
            .OrderByDescending(item => item.LastActivity).Take(8).ToArray();
        SearchSuggestions.ReplaceAll(wanted);
    }

    private bool MatchesStateFilter(InboxConversation conversation)
    {
        var latest = conversation.Requests.LastOrDefault();
        if (latest is null) return StateFilter is not ("pending" or "active");
        if (StateFilter == "pending" && !conversation.Requests.Any(item => item.State == "承認待ち")) return false;
        if (StateFilter == "active" && !conversation.Requests.Any(item => item.State is "実行中" or "追加指示の受領待ち")) return false;
        if (StateFilter == "completed" && !conversation.Requests.Any(item => item.State is not ("承認待ち" or "実行中" or "自動実行を準備" or "追加指示の受領待ち"))) return false;
        return true;
    }

    private string GetSelectedPolicyHelp(string resourceKey, string modeProperty)
    {
        var resolved = IsSelectedPending ? Selected?.ApprovalPreviewSettings : Selected?.EffectiveSettings;
        var settings = resolved ?? Selected?.Settings;
        var mode = settings is null ? null : modeProperty == "ChatApprovalMode"
            ? settings.ChatApprovalMode : modeProperty == "ChatResultMode"
                ? settings.ChatResultMode : settings.FileAttachmentApprovalMode;
        var effective = resolved is not null;
        var label = modeProperty == "ChatApprovalMode"
            ? mode switch { "auto" => DesktopText.Get("Auto"), "first" => DesktopText.Get("InboxApprovalFirstLabel"), _ => DesktopText.Get("EveryTime") }
            : modeProperty == "ChatResultMode"
                ? mode switch { "auto" => DesktopText.Get("AutoReply"), "none" => DesktopText.Get("NoSharing"), _ => DesktopText.Get("ManualShareShort") }
                : mode switch { "always" => DesktopText.Get("EveryTime"), "first" => DesktopText.Get("InboxAttachmentFirstLabel"), "auto" => DesktopText.Get("Auto"), "disabled" => DesktopText.Get("InboxDisabledLabel"), _ => DesktopText.Get("EveryTime") };
        return DesktopText.Get(resourceKey, label, DesktopText.Get(effective ? "InboxEffectivePolicy" : "InboxConfiguredPolicy"));
    }

    private void RefreshVisibleConversations()
    {
        var wanted = Conversations.Where(MatchesFilter).ToArray();
        var wantedSet = wanted.ToHashSet();
        var selected = SelectedConversation;
        var batched = EstimateCollectionEdits(VisibleConversations, wanted) >= 16;
        if (batched)
            VisibleConversations.ReplaceAll(wanted);
        else
        {
            foreach (var old in VisibleConversations.Where(item => !wantedSet.Contains(item)).ToArray()) VisibleConversations.Remove(old);
            for (var index = 0; index < wanted.Length; index++)
            {
                if (index < VisibleConversations.Count && ReferenceEquals(VisibleConversations[index], wanted[index])) continue;
                var current = VisibleConversations.IndexOf(wanted[index]);
                if (current < 0) VisibleConversations.Insert(index, wanted[index]);
                else if (current != index) VisibleConversations.Move(current, index);
            }
        }
        if (SelectedConversation is not null && !wantedSet.Contains(SelectedConversation))
        {
            SelectedConversation = null;
            Selected = null;
            IsDetailOpen = false;
        }
        else if (batched && selected is not null && wantedSet.Contains(selected))
        {
            // A Reset clears ListView's target selection. x:Bind is OneWay and the
            // page ignores null SelectionChanged events, so reapply the same source.
            OnPropertyChanged(nameof(SelectedConversation));
        }
        OnPropertyChanged(nameof(ConversationCountLabel));
        OnPropertyChanged(nameof(HasVisibleConversations));
        OnPropertyChanged(nameof(ShowWorkspaceRepairOnly));
        OnPropertyChanged(nameof(ShowChatSetupNotice));
        OnPropertyChanged(nameof(EmptyListMessage));
        OnPropertyChanged(nameof(HasConversationFilters));
        OnPropertyChanged(nameof(ShowEmptyConversationList));
        OnPropertyChanged(nameof(EmptyConversationHeading));
        OnPropertyChanged(nameof(EmptyConversationDescription));
    }

    private static int EstimateCollectionEdits<T>(IReadOnlyList<T> current, IReadOnlyList<T> wanted) where T : class
    {
        var edits = Math.Abs(current.Count - wanted.Count);
        for (var index = 0; index < Math.Min(current.Count, wanted.Count); index++)
            if (!ReferenceEquals(current[index], wanted[index])) edits++;
        return edits;
    }
    private void QueueConversationRefresh(InboxItem? changedItem = null)
    {
        if (_closing) return;
        if (changedItem is null) _conversationRefreshAll = true;
        else _pendingConversationRefreshKeys.Add(changedItem.ConversationKey);
        if (_conversationRefreshQueued) return;
        _conversationRefreshQueued = true;
        if (!App.DispatcherQueue.TryEnqueue(FlushConversationRefresh))
        {
            _conversationRefreshQueued = false;
        }
    }

    private void FlushConversationRefresh()
    {
        if (!_conversationRefreshQueued && !_conversationRefreshAll && _pendingConversationRefreshKeys.Count == 0) return;
        _conversationRefreshQueued = false;
        var refreshAll = _conversationRefreshAll;
        var changedKeys = _pendingConversationRefreshKeys.ToHashSet(StringComparer.Ordinal);
        _conversationRefreshAll = false;
        _pendingConversationRefreshKeys.Clear();
        RefreshConversations(refreshAll ? null : changedKeys);
    }

    private void RefreshConversations(HashSet<string>? changedKeys)
    {
        IEnumerable<InboxItem> refreshItems = changedKeys is null
            ? Requests : Requests.Where(item => changedKeys.Contains(item.ConversationKey));
        var groups = refreshItems.GroupBy(item => item.ConversationKey)
            .ToDictionary(group => group.Key, group => group.OrderBy(item => item.ReceivedAt).ToArray());
        var byKey = Conversations.ToDictionary(item => item.Key);
        foreach (var existing in Conversations.Where(item => item.Requests.Count > 0 &&
            (changedKeys is null || changedKeys.Contains(item.Key)) && !groups.ContainsKey(item.Key)).ToArray())
        {
            existing.PreviousRequestCount = existing.RequestCount;
            existing.Requests.Clear();
            if (existing.Snapshot is { } snapshot)
            {
                existing.Snapshot = snapshot with { State = snapshot.State is "pending" or "running" ? "interrupted" : snapshot.State };
                ApplyRestoredPresentation(existing);
            }
        }
        foreach (var group in groups.OrderByDescending(pair => pair.Value[^1].ReceivedAt))
        {
            if (changedKeys is not null && !changedKeys.Contains(group.Key)) continue;
            var conversation = byKey.GetValueOrDefault(group.Key);
            if (conversation is null)
            {
                conversation = new InboxConversation(group.Key);
                Conversations.Add(conversation);
            }
            var items = group.Value;
            foreach (var oldRequest in conversation.Requests.Where(request => !items.Contains(request)).ToArray())
                conversation.Requests.Remove(oldRequest);
            for (var index = 0; index < items.Length; index++)
            {
                var current = conversation.Requests.IndexOf(items[index]);
                if (current < 0) conversation.Requests.Insert(index, items[index]);
                else if (current != index) conversation.Requests.Move(current, index);
            }
            var latest = items[^1];
            conversation.Identity = $"{latest.Request.Provider}  /  {latest.Request.ChannelId}  /  {latest.Request.ThreadId}  /  {latest.Request.UserId}";
            var provider = latest.Request.Provider switch { "mattermost" => "Mattermost", "slack" => "Slack", "discord" => "Discord", _ => latest.Request.Provider };
            conversation.Title = $"{provider} · {latest.Request.UserId}";
            conversation.Location = DesktopText.Get("ConversationLocation", latest.Request.ChannelId, latest.Request.ThreadId);
            conversation.LatestPrompt = latest.Prompt;
            var stateItem = items.FirstOrDefault(item => item.State == "実行中") ??
                items.FirstOrDefault(item => item.State == "承認待ち") ?? latest;
            conversation.StateSummary = stateItem.StateDisplay;
            conversation.StateTone = stateItem.StateTone;
            conversation.Activity = latest.ReceivedAt.ToString("g", System.Globalization.CultureInfo.CurrentCulture);
            conversation.RequestCount = (int)Math.Min(int.MaxValue, (long)conversation.PreviousRequestCount + items.Length);
            UpdateConversationSnapshot(conversation, latest, stateItem);
            conversation.RefreshPresentation();
        }
        var sorted = Conversations.OrderByDescending(item => item.LastActivity).ToArray();
        var evicted = sorted.Skip(500).Where(item => item.Requests.Count == 0).ToHashSet();
        foreach (var old in evicted) Conversations.Remove(old);
        if (evicted.Count > 0) sorted = sorted.Where(item => !evicted.Contains(item)).ToArray();
        for (var index = 0; index < sorted.Length; index++)
        {
            if (ReferenceEquals(Conversations[index], sorted[index])) continue;
            var current = Conversations.IndexOf(sorted[index]);
            if (current != index) Conversations.Move(current, index);
        }
        RefreshVisibleConversations();
        OnPropertyChanged(nameof(QueueSummary));
        OnPropertyChanged(nameof(ConversationRequests));
        OnPropertyChanged(nameof(SelectedRequestCountLabel));
        OnPropertyChanged(nameof(ShowRequestPicker));
        if (SelectedConversation is not null && !Conversations.Contains(SelectedConversation))
        {
            SelectedConversation = null; Selected = null; IsDetailOpen = false;
        }
        else if (SelectedConversation is not null && (Selected is null || !SelectedConversation.Requests.Contains(Selected)))
            Selected = PreferredRequest(SelectedConversation);
        NotifyRestoredSelection();
        QueueConversationSave();
    }
    public Func<InboxItem, CancellationToken, Task<bool>>? ConfirmAsync { get; set; }
    public Func<InboxItem, string, Task<bool>>? ConfirmReplyAsync { get; set; }
    public Func<AppServerApproval, CancellationToken, Task<AppServerDecision>>? ServerApprovalHandler { get; set; }
    public Func<AppServerInput, CancellationToken, Task<IReadOnlyDictionary<string, string[]>?>>? ServerInputHandler { get; set; }

    public ChatInboxViewModel() : this(null) { }

    internal ChatInboxViewModel(Func<string, Task<IChatTransport>>? transportFactory)
    {
        _connectionTransportFactory = transportFactory ?? CreateConnectionTransportAsync;
        _runner = new SessionAgentRunner(_sessions);
        _serverRunner = new AppServerSessionRunner(_sessions);
        Requests.CollectionChanged += Requests_CollectionChanged;
    }

    private void Requests_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var pair in _requestHandlers)
            {
                _ = CompleteRequestActionsAsync(pair.Key);
                pair.Key.PropertyChanged -= pair.Value;
                pair.Key.LiveOutput.Dispose();
            }
            _requestHandlers.Clear();
        }
        else if (e.OldItems is not null)
        {
            foreach (InboxItem item in e.OldItems)
            {
                _ = CompleteRequestActionsAsync(item);
                var conversation = Conversations.FirstOrDefault(row => row.Requests.Contains(item));
                if (conversation is not null && conversation.PreviousRequestCount < int.MaxValue)
                    conversation.PreviousRequestCount++;
                if (_requestHandlers.Remove(item, out var handler)) item.PropertyChanged -= handler;
                item.LiveOutput.Dispose();
            }
        }
        if (e.NewItems is not null)
        {
            foreach (InboxItem item in e.NewItems)
            {
                PropertyChangedEventHandler handler = (_, args) =>
                {
                    if (args.PropertyName == nameof(InboxItem.State) && item.State != "承認待ち")
                        _ = CompleteRequestActionsAsync(item);
                    if (args.PropertyName == nameof(InboxItem.State)) { NotifyPendingApprovalPresentation(); OnPropertyChanged(nameof(HasKeepAwakeWork)); }
                    if (args.PropertyName is nameof(InboxItem.State) or nameof(InboxItem.Workspace)) QueueConversationRefresh(item);
                    if (ReferenceEquals(item, Selected))
                    {
                        if (args.PropertyName == nameof(InboxItem.ResultText)) OnPropertyChanged(nameof(HasSelectedResult));
                        if (args.PropertyName is nameof(InboxItem.State) or nameof(InboxItem.SessionLabel) or
                            nameof(InboxItem.ApprovalPreviewSettings) or nameof(InboxItem.IsApprovalPreviewUnavailable))
                        {
                            OnPropertyChanged(nameof(IsSelectedPending));
                            NotifySelectedPolicyPresentation();
                        }
                        if (args.PropertyName == nameof(InboxItem.FullOutput)) OnPropertyChanged(nameof(SelectedOutput));
                        if (args.PropertyName == nameof(InboxItem.Usage)) OnPropertyChanged(nameof(SelectedUsage));
                        if (args.PropertyName == nameof(InboxItem.AttachmentStatus))
                        {
                            OnPropertyChanged(nameof(SelectedAttachmentStatus));
                            OnPropertyChanged(nameof(HasSelectedAttachmentStatus));
                            SendAttachmentsCommand.NotifyCanExecuteChanged();
                        }
                    }
                };
                item.PropertyChanged += handler;
                _requestHandlers[item] = handler;
            }
        }
        NotifyPendingApprovalPresentation();
        OnPropertyChanged(nameof(HasKeepAwakeWork));
        QueueConversationRefresh();
    }

    private bool CanApprove() => !_closing && !IsExecuting && !IsConnectionActionInProgress && IsConnectionConfirmed && Selected is { State: "承認待ち" } item && ReferenceEquals(item.Transport, _transport);

    [RelayCommand(CanExecute = nameof(CanConnectMattermost))]
    private Task ConnectMattermostAsync() => ConnectProviderAsync("mattermost");

    [RelayCommand(CanExecute = nameof(CanConnectSlack))]
    private Task ConnectSlackAsync() => ConnectProviderAsync("slack");

    [RelayCommand(CanExecute = nameof(CanConnectDiscord))]
    private Task ConnectDiscordAsync() => ConnectProviderAsync("discord");

    private async Task<IChatTransport> CreateConnectionTransportAsync(string provider)
    {
#if CAB_DISCORD_FIXTURE
        var endpoint = Environment.GetEnvironmentVariable("CAB_DISCORD_FIXTURE_URL");
        if (provider == "discord" && !string.IsNullOrWhiteSpace(endpoint))
        {
            var parent = Directory.GetParent(_store.DirectoryPath);
            var settings = await _store.LoadAsync();
            if (parent is null || !Guid.TryParseExact(parent.Name, "D", out _) ||
                !File.Exists(Path.Combine(_store.DirectoryPath, ".cab-discord-fixture")) ||
                settings.DiscordBotToken != "offline-discord-fixture")
                throw new InvalidOperationException("Isolated Discord fixture profile is missing.");
            return DiscordGatewayTransport.CreateLoopbackFixture(new Uri(endpoint), _sessions);
        }
#endif
        return provider switch
        {
            "mattermost" => new MattermostWebSocketTransport(),
            "slack" => new SlackSocketModeTransport(),
            "discord" => new DiscordGatewayTransport(),
            _ => throw new ArgumentException("Unsupported chat provider.", nameof(provider))
        };
    }

    private async Task ConnectAsync(IChatTransport transport)
    {
        if (IsConnected || _closing) { await transport.DisposeAsync(); return; }
        HasTransportError = false;
        ProgressNotice = "";
        IsConnected = true;
        _disconnecting = false;
        IsConnectionConfirmed = false;
        Status = DesktopText.Get("InboxPreparingConnection");
        try
        {
            await EnsureConversationsRestoredAsync();
            var settings = await _store.LoadAsync();
            var allowed = transport switch
            {
                MattermostWebSocketTransport => settings.MattermostAllowedUserIds,
                DiscordGatewayTransport => settings.DiscordAllowedUserIds,
                _ => settings.SlackAllowedUserIds
            };
            if (string.IsNullOrWhiteSpace(allowed))
                ProgressNotice = DesktopText.Get("InboxFirstRequestNeedsApproval");
            if (transport is DiscordGatewayTransport &&
                (string.IsNullOrWhiteSpace(settings.DiscordBotToken) ||
                 !settings.DiscordAllowDirectMessages && string.IsNullOrWhiteSpace(settings.DiscordAllowedGuildIds)))
            {
                await transport.DisposeAsync();
                IsConnected = false;
                ReportConnectionError("DiscordInboxConfigurationMissing");
                return;
            }
            Volatile.Write(ref _accessSettings, settings);
            await _history.ListAsync();
            await _audit.ListAsync();
            await _sessions.ListAsync();
            if (_closing) { await transport.DisposeAsync(); IsConnected = false; return; }
            if (!IsValidInboxWorkspacePath(settings.WorkspaceRoot) || !Directory.Exists(settings.WorkspaceRoot))
            {
                await transport.DisposeAsync();
                IsConnected = false;
                HasWorkspaceError = true;
                return;
            }
            if (Volatile.Read(ref _accessSettings)?.WorkspaceRoot == settings.WorkspaceRoot)
                HasWorkspaceError = false;
            // Reconnection invalidates pending work from the previous connection.
            Requests.Clear();
            _notifiedRequests.Clear();
            _automaticallyAttempted.Clear();
            _approvalReasonsLogged.Clear();
            Selected = null;
            _transport = transport;
            App.DispatcherQueue.TryEnqueue(StartScheduleTimer);
            _connectionSettings = settings;
            NotifyConnectionPresentation();
            var connection = new CancellationTokenSource();
            _connection = connection;
            SubscribeConnectionEvents(transport, settings, connection);
            Status = DesktopText.Get("InboxConnectingWaiting");
            _receiveTask = ReceiveAsync(transport, settings, connection);
        }
        catch (Exception)
        {
            await transport.DisposeAsync();
            ReportConnectionError("InboxConnectionFailed");
            IsConnectionConfirmed = false;
            IsConnected = false;
        }
    }

    private async Task ReceiveAsync(IChatTransport transport, BridgeSettings settings, CancellationTokenSource connection)
    {
        var cancellationToken = connection.Token;
        var receivedAudits = new ReceivedAuditQueue(_audit, _ => ReportReceivedAuditFailure(connection));
        try
        {
            await transport.RunAsync(settings, async (request, token) =>
            {
                // The socket retains its authenticated identity, but each new request uses
                // the latest saved execution defaults and access rules.
                BridgeSettings accessSettings;
                try { accessSettings = await _store.LoadAsync(token); }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or
                    System.Security.Cryptography.CryptographicException or ArgumentException or FormatException)
                {
                    Volatile.Write(ref _accessSettings, null);
                    App.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ReferenceEquals(_connection, connection) && !cancellationToken.IsCancellationRequested &&
                            Volatile.Read(ref _accessSettings) is null) ReportPermissionsLoadError();
                    });
                    return;
                }
                if (!IsValidInboxWorkspacePath(accessSettings.WorkspaceRoot))
                {
                    Volatile.Write(ref _accessSettings, null);
                    App.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ReferenceEquals(_connection, connection) && !cancellationToken.IsCancellationRequested &&
                            Volatile.Read(ref _accessSettings) is null) ReportInvalidWorkspaceSettings();
                    });
                    return;
                }
                Volatile.Write(ref _accessSettings, accessSettings);
                if (request.IsAccessRequest && ChatControlCommand.Parse(request.Text).Kind is ChatControlCommandKind.Attach) return;
                if (request.IsAccessRequest)
                {
                    // The user may have been allowed since the transport filtered this post.
                    if (!ChatAccessPolicy.IsAllowed(accessSettings, request.Provider, request.UserId))
                    {
                        await QueueAccessRequestAsync(transport, accessSettings, settings, request, token);
                        return;
                    }
                    request = request with { IsAccessRequest = false };
                }
                if (_disconnecting || !CanReceive(accessSettings, request, settings)) return;
                await QueueReceivedAuditAsync(receivedAudits, request, cancellationToken);
                // A full queue can yield while the user revokes access or disconnects.
                cancellationToken.ThrowIfCancellationRequested();
                var latestAccess = Volatile.Read(ref _accessSettings);
                if (_disconnecting || latestAccess is null || !CanReceive(latestAccess, request, settings)) return;
                accessSettings = latestAccess;
                if (request.CancellationTargetMessageId is not null)
                {
                    await TryHandleChatControlAsync(transport, accessSettings, request, token);
                    return;
                }
                // While selecting a local session, replies must not create a different session
                // for that same owner/root before the PC has confirmed the attachment.
                if (LocalClaudeAttach is { } pendingAttach && pendingAttach.ExpiresAt > DateTimeOffset.UtcNow &&
                    request.MessageId != request.ThreadId && CreateControlScope(request, accessSettings) == pendingAttach.Key)
                {
                    await ReplyToControlAsync(transport, accessSettings, request, DesktopText.Get("ClaudeAttachWaiting"), token);
                    return;
                }
                if (await _approvalBroker.TryHandleAsync(request, token)) return;
                if (await TryHandleChatAnswerAsync(transport, accessSettings, request, token)) return;
                if (await TryHandleAgentCommandAsync(transport, accessSettings, request, token)) return;
                if (await TryHandleChatControlAsync(transport, accessSettings, request, token)) return;
                var completion = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!App.DispatcherQueue.TryEnqueue(() => completion.TrySetResult(
                    AcceptReceivedRequestAsync(request, transport, accessSettings, token)))) completion.TrySetCanceled();
                await await completion.Task;
            }, cancellationToken);
            Status = DesktopText.Get("InboxConnectionEnded");
            HasTransportError = !_disconnecting && !_closing && !cancellationToken.IsCancellationRequested;
        }
        catch (OperationCanceledException) { Status = DesktopText.Get("InboxDisconnectedNotice"); }
        catch (DiscordConfigurationException error)
        {
            ReportConnectionError(error.Code switch
            {
                "missing_configuration" => "DiscordInboxConfigurationMissing",
                "authentication" => "DiscordInboxAuthenticationFailed",
                "message_content_intent" => "DiscordInboxMessageContentRequired",
                "missing_permissions" => "DiscordInboxPermissionsRequired",
                _ => "InboxReconnectFailed"
            });
        }
        catch (Exception)
        {
            // Provider error payloads can contain tokens or socket URLs.
            ReportConnectionError("InboxReconnectFailed");
        }
        finally
        {
            IsConnectionConfirmed = false;
            ConnectionEnded?.Invoke();
            if (!_disconnecting && !_closing)
                await AuditConnectionAsync(ProviderOf(transport), "connection_lost",
                    HasTransportError ? AuditCodes.ConnectionError : AuditCodes.ConnectionEnded);
            RequestExecutionCancellation(CancellationReasons.ConnectionLost);
            connection.Cancel();
            try
            {
                if (!await receivedAudits.CompleteAndDrainAsync(TimeSpan.FromMilliseconds(1500)))
                    ReportReceivedAuditFailure(connection);
            }
            finally { await receivedAudits.DisposeAsync(); }
            foreach (var item in Requests.Where(item => item.State == "承認待ち")) item.State = "接続終了・再受信が必要";
            ClearAccessRequests();
            ApproveCommand.NotifyCanExecuteChanged();
            RejectCommand.NotifyCanExecuteChanged();
            SendResultCommand.NotifyCanExecuteChanged();
            // Keep reconnect disabled until old execution and transport cleanup finish.
            if (ApproveCommand.ExecutionTask is { IsCompleted: false } execution) await execution;
            if (SendResultCommand.ExecutionTask is { IsCompleted: false } reply) await reply;
            if (SendAttachmentsCommand.ExecutionTask is { IsCompleted: false } attachments) await attachments;
            await FinishConnectionProgressAsync(transport);
            await _connectionNotice;
            await transport.DisposeAsync();
            if (ReferenceEquals(_transport, transport)) { _transport = null; _connectionSettings = null; OnPropertyChanged(nameof(ConnectionProvider)); }
            if (ReferenceEquals(_connection, connection)) _connection = null;
            connection.Dispose();
            IsConnectionConfirmed = false;
            IsConnected = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectAsync()
    {
        if (!CanDisconnect()) return;
        IsConnectionActionInProgress = true;
        try { await DisconnectCoreAsync(); }
        catch (Exception)
        {
            if (!_closing) ReportConnectionError("InboxDisconnectFailed");
        }
        finally { IsConnectionActionInProgress = false; }
    }

    private async Task DisconnectTransportAsync()
    {
        var connection = _connection;
        var receive = _receiveTask;
        _disconnecting = true;
        HasTransportError = false;
        var wasConfirmed = IsConnectionConfirmed;
        IsConnectionConfirmed = false;
        if (_transport is { } closingTransport)
            await AuditConnectionAsync(ProviderOf(closingTransport), "disconnected",
                _closing ? AuditCodes.DisconnectedAppClosing : _disconnectDetail);
        _disconnectDetail = AuditCodes.DisconnectedByUser;
        RequestExecutionCancellation(CancellationReasons.Disconnected);
        if (wasConfirmed && _transport is { } transport && Volatile.Read(ref _accessSettings) is { } settings)
        {
            await _connectionNotice;
            await NotifyConnectionAsync(transport, settings,
                DesktopText.Get("InboxDisconnectChatNotice"));
        }
        connection?.Cancel();
        if (receive is not null) await receive;
    }

    [RelayCommand(CanExecute = nameof(CanApprove))]
    private async Task ApproveAsync()
    {
        var item = Selected;
        if (item is null || !CanApprove()) return;
        IsExecuting = true;
        _activeItem = item;
        NotifyActiveRequestProperties();
        var approvedByNotification = ReferenceEquals(_notificationApprovedItem, item);
        var approvedAutomatically = ReferenceEquals(_automaticallyApprovedItem, item);
        ExecutionRecord? record = null;
        var terminalRecorded = false;
        IncomingAttachmentLease? incomingFiles = null;
        try
        {
            var connection = _connection;
            if (connection is null || connection.IsCancellationRequested) return;
            _execution = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
            _executionConnectionToken = connection.Token;
            _executionCancellationReason = null;
            CancelCommand.NotifyCanExecuteChanged();
            var token = _execution.Token;
            if (!await CheckAccessAsync(item, token)) return;
            // Automatic approval reaches switch commands only when the user opted in; it skips the dialog like a notification approval.
            if (WorkspaceChatCommand.TryParseWorktree(item.Prompt, out var requestedWorktree))
            {
                await ChangeWorkspaceAsync(item, "", approvedByNotification, approvedAutomatically, token, requestedWorktree);
                return;
            }
            if (WorkspaceChatCommand.TryParse(item.Prompt, out var requestedWorkspace))
            {
                await ChangeWorkspaceAsync(item, requestedWorkspace, approvedByNotification, approvedAutomatically, token);
                return;
            }
            if (AgentChatCommand.TryParse(item.Prompt, out var switchCommand))
            {
                await ChangeAgentAsync(item, switchCommand, approvedByNotification, approvedAutomatically, token);
                return;
            }
            var key = CreateSessionKey(item);
            using var conversationOperation = _sessions.TryBeginConversationOperation(key)
                ?? throw new InvalidOperationException(DesktopText.Get("AgentSwitchBusy"));
            var binding = await _sessions.FindExecutionBindingAsync(key, token);
            var workspaceSettings = await _sessions.ApplyWorkspaceAsync(key, await _store.LoadAsync(token), token);
            var effectiveSettings = ConversationExecutionPolicy.GetEffectiveSettings(workspaceSettings, binding);
            if (binding is { } attached && attached.HasLocalClaudeProvenance() &&
                (!item.Request.IsDirectMessage || !SessionStore.IsLocalClaudeChatBindingValid(attached, key, effectiveSettings)))
                throw new InvalidOperationException(DesktopText.Get("ClaudeAttachUnavailable"));
            if (binding is { } codexAttach && codexAttach.HasLocalCodexProvenance() &&
                (!item.Request.IsDirectMessage || !SessionStore.IsLocalCodexChatBindingValid(codexAttach, key, effectiveSettings)))
                throw new InvalidOperationException(DesktopText.Get("ClaudeAttachUnavailable"));
            if (binding is { } qwenAttach && qwenAttach.HasLocalQwenProvenance() &&
                (!item.Request.IsDirectMessage || item.Request.GuildId is not null ||
                 !SessionStore.IsLocalQwenChatBindingValid(qwenAttach, key, effectiveSettings)))
                throw new InvalidOperationException(DesktopText.Get("LocalQwenUnavailable"));
            item.EffectiveSettings = effectiveSettings;
            item.ApprovalPreviewSettings = effectiveSettings;
            item.IsApprovalPreviewUnavailable = false;
            item.Workspace = effectiveSettings.WorkspaceRoot;
            if (!ExecutionPolicy.IsWorkspaceTrusted(effectiveSettings, effectiveSettings.WorkspaceRoot))
                throw new InvalidOperationException(DesktopText.Get("WorkspaceOutsideTrustedRootsShort"));
            if (approvedAutomatically && await _sessions.CheckApprovalAsync(key, effectiveSettings, binding, token: token) is { Required: true } recheck)
            {
                await AuditApprovalRequiredAsync(item, recheck, token);
                NotifyPendingRequest(item);
                Status = DesktopText.Get("InboxApprovalRequiredAgain");
                return;
            }
            item.ExecutionPolicyFingerprint = ConversationExecutionPolicy.GetFingerprint(key, effectiveSettings);
            item.AllowsResultSharing = effectiveSettings.ChatResultMode != "none";
            var requestedModel = effectiveSettings.AgentModel;
            var requestedEffort = effectiveSettings.AgentReasoningEffort;
            item.SessionLabel = binding is null ? DesktopText.Get("InboxNewConversation") : DesktopText.Get("InboxContinueSession", binding.SessionId);
            item.SessionLabel += DesktopText.Get("InboxSessionModel", requestedModel ?? DesktopText.Get("CliDefault"), requestedEffort ?? DesktopText.Get("CliDefault"));
            item.SessionLabel += DesktopText.Get("InboxConversationOwner", item.UserIdentity);
            item.SessionLabel += DesktopText.Get("InboxSessionPolicy", ApprovalLabel(effectiveSettings.ChatApprovalMode), ResultLabel(effectiveSettings.ChatResultMode), PermissionDisplay(effectiveSettings));
            if (!approvedByNotification && !approvedAutomatically && (ConfirmAsync is null || !await ConfirmAsync(item, token))) return;
            if (item.State != "承認待ち" || token.IsCancellationRequested) return;
            if (!await CheckAccessAsync(item, token)) return;
            record = new ExecutionRecord
            {
                StartedAt = DateTimeOffset.UtcNow, Source = item.Request.Provider,
                ChannelId = item.Request.ChannelId, ThreadId = item.Request.ThreadId,
                UserId = item.Request.UserId, WorkspaceRoot = item.Workspace,
                SessionId = binding?.SessionId, Status = "running",
                AgentModel = requestedModel,
                AgentReasoningEffort = requestedEffort
            };
            await _history.RecordAsync(record, _execution.Token);
            item.ExecutionId = record.Id;
            var approvalMethod = approvedAutomatically ? AuditCodes.ApprovedAutomatically
                : approvedByNotification ? _notificationApprovalMethod : AuditCodes.ApprovedInApp;
            await _audit.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, "approved", record.Id, item.Request.Provider,
                item.Request.ChannelId, item.Request.ThreadId) { Detail = approvalMethod }, _execution.Token);
            await _audit.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, "started", record.Id, item.Request.Provider,
                item.Request.ChannelId, item.Request.ThreadId) { Execution = AuditExecutionContext.From(effectiveSettings) }, _execution.Token);
            item.State = "実行中";
            item.FullOutput = DesktopText.Get("InboxAgentRunning");
            item.Usage = DesktopText.Get("UsageRunning");
            await StartProgressAsync(item);
            incomingFiles = await PrepareIncomingFilesAsync(item, token);
            var attachmentBefore = await CaptureAttachmentBaselineAsync(item, effectiveSettings, token);
            if (!await CheckAccessAsync(item, token)) return;
            var agentPrompt = FileAttachmentAgentPrompt.Build(incomingFiles?.BuildPrompt(item.Request.Text) ?? item.Request.Text,
                item.AttachmentSettingsAtStart ?? effectiveSettings, attachmentBefore is not null);
            agentPrompt = await WithChannelMemoryAsync(item, agentPrompt, token);
            var progress = TapActivity(item, item.LiveOutput.Begin());
            NotifyActiveRequestProperties();
            AgentRunResult result;
            try
            {
                using var incomingExecution = incomingFiles?.BeginExecutionScope();
                result = effectiveSettings.AgentMode == "app-server"
                    ? await _serverRunner.RunAsync(key, effectiveSettings, agentPrompt,
                        new AppServerRunOptions(ApprovalHandler: (approval, ct) => HandleApprovalAsync(item, approval, ct), InputHandler: (input, ct) => HandleChatInputAsync(item, input, ct), Progress: progress,
                            ActiveTurnChanged: turn => SetActiveTurn(item, turn)), _execution.Token)
                    : await _runner.RunAsync(key, effectiveSettings, agentPrompt, _execution.Token, progress,
                        turn => SetActiveTurn(item, turn), options: new AppServerRunOptions(
                            ApprovalHandler: (approval, ct) => HandleApprovalAsync(item, approval, ct),
                            InputHandler: (input, ct) => HandleChatInputAsync(item, input, ct)));
                // Preserve the CLI outcome before session/history/cleanup work can
                // fail. A recording error must never turn a successful CLI into a
                // failed execution or lose its exit code and usage.
                record = record with
                {
                    FinishedAt = DateTimeOffset.UtcNow,
                    Status = result.Success ? "completed" : "failed",
                    ExitCode = result.ExitCode,
                    SessionId = result.Claude?.SessionId ?? result.Codex?.SessionId ?? result.CliSession?.SessionId,
                    Usage = result.Usage,
                    Metrics = result.Metrics
                };
            }
            finally
            {
                await CloseActiveTurnAsync(item);
                item.LiveOutput.Finish();
                NotifyActiveRequestProperties();
            }
            var output = (result.Claude?.FinalMessage ?? result.Codex?.FinalMessage ??
                    (result.CliSession is { } cliSession ? cliSession.FinalMessage ?? "" : result.Output)) + (string.IsNullOrEmpty(result.Error) ? "" : "\n" + result.Error);
            var needsLogin = !result.Success && effectiveSettings.AgentProvider == AgentProfile.Claude &&
                (output.Contains("Not logged in", StringComparison.OrdinalIgnoreCase) ||
                 output.Contains("Please run /login", StringComparison.OrdinalIgnoreCase));
            if (needsLogin)
                output = DesktopText.Get("InboxClaudeLoginInstructions") + Environment.NewLine + Environment.NewLine + output;
            item.Usage = UsageUi.UsageSummaryFormatter.Format(result.Usage, result.Metrics);
            item.ProgressUsage = FormatProgressUsage(result.Usage, ChatProgressDetail.Normalize(item.Settings.ChatProgressDetail) != ChatProgressDetail.Detailed);
            if (result.HasOutputTruncated) output += Environment.NewLine + DesktopText.Get("InboxOutputTruncated");
            item.FullOutput = BoundOutput(output);
            // Keep the reply preview and displayed output bounded for the 100-item inbox cap.
            var reply = ExtractReply(result);
            item.AttachmentNamedFiles = FileAttachmentMarkers.Extract(reply);
            reply = FileAttachmentMarkers.Strip(reply);
            item.ResultText = reply.Length > 4001 ? reply[..4001] : reply;
            item.State = result.Success ? "完了" : $"失敗 ({result.ExitCode})";
            var updated = await _sessions.FindAsync(key);
            if (result.Success && updated is not null && await CheckAccessAsync(item, token))
            {
                await _sessions.CompleteAgentHandoffAsync(key, updated.SessionId, token);
                try
                {
                    var answer = reply;
                    if (!string.IsNullOrWhiteSpace(answer) && (await new AgentConnectionStore().ListAsync(token)).Count > 0)
                        await new ConversationSummaryStore().RecordAsync(key, AgentProfile.ResolveProvider(effectiveSettings),
                            updated.SessionId, SummaryPrompt(item),
                            answer[..Math.Min(answer.Length, 90000)], token);
                }
                catch (Exception) { NotificationStatus = DesktopText.Get("AgentSummarySaveFailed"); }
            }
            if (result.Success && !approvedAutomatically && effectiveSettings.ChatApprovalMode == "first" && updated is not null &&
                await CheckAccessAsync(item, token))
                await _sessions.SetFirstApprovalFingerprintAsync(key, item.ExecutionPolicyFingerprint!,
                    ConversationExecutionPolicy.GetFingerprintComponents(key, effectiveSettings), token);
            if (updated is not null) item.SessionLabel = DesktopText.Get("InboxUpdatedSessionLabel", updated.SessionId,
                requestedModel ?? DesktopText.Get("CliDefault"), requestedEffort ?? DesktopText.Get("CliDefault"));
            record = record with { SessionId = updated?.SessionId ?? record.SessionId };
            try { await _history.RecordAsync(record); }
            catch (Exception exception)
            {
                record = record with { HistorySaveDiagnostic = ExecutionExceptionDiagnostic.Create(exception) };
                throw;
            }
            terminalRecorded = true;
            await _audit.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, record.Status, record.Id, item.Request.Provider,
                item.Request.ChannelId, item.Request.ThreadId)
            {
                Failure = record.Status != "failed" ? null
                    : needsLogin ? new AuditFailure(AuditFailure.LoginRequired, result.ExitCode)
                    : result.ExitCode != 0 ? new AuditFailure(AuditFailure.ExitCodeCategory, result.ExitCode)
                    : new AuditFailure(AuditFailure.AgentReported, result.ExitCode)
            });
            await FinishExecutionProgressAsync(item, result.Success ? ChatProgressState.Completed : ChatProgressState.Failed);
            try
            {
                if (!await CheckAccessAsync(item, token)) return;
                Status = needsLogin ? DesktopText.Get("InboxClaudeLoginRequired")
                    : result.Success ? DesktopText.Get("InboxResultReady")
                    : DesktopText.Get("InboxExecutionFailed");
                if (result.Success && effectiveSettings.ChatResultMode == "auto" && item.ResultText.Length > 0)
                {
                    await item.Transport.ReplyAsync(item.Request, BoundedReply(item.ResultText), token);
                    item.IsResultBodySent = true;
                    await AuditAsync("reply_sent", item.Request, record.Id, token);
                    Status = DesktopText.Get("InboxResultAutoShared");
                }
                else
                {
                    if (item.Progress is null)
                        await item.Transport.ReplyAsync(item.Request,
                            DesktopText.Get("InboxExecutionStateChatNotice", item.StateDisplay), token);
                    if (effectiveSettings.ChatResultMode == "none")
                        Status = result.Success ? DesktopText.Get("InboxResultPrivateSuccess")
                            : DesktopText.Get("InboxResultPrivateFailed");
                }
            }
            catch (Exception)
            {
                Status = DesktopText.Get("InboxStatusReplyFailed");
                await AuditAsync("reply_failed", item.Request, record.Id);
            }
            if (result.Success)
                await DiscoverCompletedAttachmentsAsync(item, attachmentBefore, updated?.SessionId ?? UntrackedAttachmentSession(item), token);
        }
        catch (OperationCanceledException) when (record is null or { Status: "running" })
        {
            item.State = "キャンセル"; Status = DesktopText.Get("InboxExecutionCancelled");
            item.Usage = UsageUi.UsageSummaryFormatter.Format(null, null);
            var cancellationReason = ResolveCancellationReason();
            await FinishExecutionProgressAsync(item, ChatProgressState.Cancelled);
            if (record is not null)
            {
                await FinishFailureAsync(record, "cancelled", item.Request, cancellationReason);
                record = record with { FinishedAt = DateTimeOffset.UtcNow, Status = "cancelled" };
            }
            if (item.Progress is null) await NotifyRequestAsync(item, DesktopText.Get("InboxCancelChatNotice"));
        }
        catch (IncomingFilesException)
        {
            item.State = "添付受信エラー";
            item.FullOutput = IncomingFilesFailedText(item.Request.Provider);
            Status = item.FullOutput;
            await FinishProgressAsync(item, ChatProgressState.Failed);
            if (record is not null && record.Status == "running")
            {
                await FinishFailureAsync(record, "failed", item.Request);
                record = record with { FinishedAt = DateTimeOffset.UtcNow, Status = "failed" };
            }
            await NotifyRequestAsync(item, item.FullOutput);
        }
        catch (Exception exception)
        {
            record = await HandleExecutionExceptionAsync(item, exception, record, terminalRecorded);
            await FinishExecutionProgressAsync(item, ChatProgressState.Failed);
        }
        finally
        {
            try { await CloseActiveTurnAsync(item); }
            catch (Exception exception)
            {
                record = await HandleExecutionExceptionAsync(item, exception, record, terminalRecorded);
            }
            try { if (incomingFiles is not null) await incomingFiles.DisposeAsync(); }
            catch (Exception exception)
            {
                record = await HandleExecutionExceptionAsync(item, exception, record, terminalRecorded);
            }
            try { if (record is not null) _history.EndTracking(record.Id); }
            catch (Exception exception)
            {
                record = await HandleExecutionExceptionAsync(item, exception, record, terminalRecorded);
            }
            var execution = _execution;
            _execution = null;
            try { execution?.Dispose(); }
            catch (Exception exception)
            {
                record = await HandleExecutionExceptionAsync(item, exception, record, terminalRecorded);
            }
            _activeItem = null;
            IsExecuting = false;
            ConnectMattermostCommand.NotifyCanExecuteChanged();
            ConnectSlackCommand.NotifyCanExecuteChanged();
            ConnectDiscordCommand.NotifyCanExecuteChanged();
            SendResultCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanApprove))]
    private async Task RejectAsync()
    {
        var item = Selected;
        if (item is null || !CanApprove()) return;
        IsExecuting = true;
        try
        {
            await AuditAsync("rejected", item.Request, null);
            item.State = "拒否";
            Status = DesktopText.Get("InboxRequestRejected");
            await FinishProgressAsync(item, ChatProgressState.Rejected);
            if (item.Progress is null) await NotifyRequestAsync(item, DesktopText.Get("InboxRejectChatNotice"));
        }
        catch (Exception) { Status = DesktopText.Get("InboxRejectRecordFailed"); }
        finally { IsExecuting = false; }
        ApproveCommand.NotifyCanExecuteChanged();
        RejectCommand.NotifyCanExecuteChanged();
    }

    public async Task<Notifications.PendingNotificationActionResult> ApproveNotificationAsync(InboxItem item,
        string approvalMethod = AuditCodes.ApprovedByNotification)
    {
        bool IsAvailable() => !_closing && Requests.Contains(item) && IsConnectionConfirmed &&
            ReferenceEquals(item.Transport, _transport) && _connection is { IsCancellationRequested: false } &&
            item.State == "承認待ち";
        if (!IsAvailable())
        {
            TraceUnavailableNotification(item);
            return Notifications.PendingNotificationActionResult.Unavailable;
        }
        if (IsExecuting || IsConnectionActionInProgress || ApproveCommand.IsRunning || RejectCommand.IsRunning)
        {
            App.PendingRequestNotifications?.TraceDecision("command_busy");
            return Notifications.PendingNotificationActionResult.Busy;
        }
        RevealRequest(item);
        // Revealing a request can synchronously change selection through UI bindings.
        // Never let a notification authorize whichever request became selected instead.
        if (!IsAvailable() || !ReferenceEquals(Selected, item))
        {
            App.PendingRequestNotifications?.TraceDecision("selection_or_state_changed");
            return Notifications.PendingNotificationActionResult.Unavailable;
        }
        if (IsExecuting || IsConnectionActionInProgress || ApproveCommand.IsRunning || RejectCommand.IsRunning)
            return Notifications.PendingNotificationActionResult.Busy;
        _notificationApprovedItem = item;
        _notificationApprovalMethod = approvalMethod;
        try { await ApproveCommand.ExecuteAsync(null); }
        finally { _notificationApprovedItem = null; _notificationApprovalMethod = AuditCodes.ApprovedByNotification; }
        return item.State != "承認待ち" ? Notifications.PendingNotificationActionResult.Completed
            : Notifications.PendingNotificationActionResult.Unavailable;
    }

    public async Task<Notifications.PendingNotificationActionResult> RejectNotificationAsync(InboxItem item)
    {
        bool IsAvailable() => !_closing && Requests.Contains(item) && IsConnectionConfirmed &&
            ReferenceEquals(item.Transport, _transport) && _connection is { IsCancellationRequested: false } &&
            item.State == "承認待ち";
        if (!IsAvailable())
        {
            TraceUnavailableNotification(item);
            return Notifications.PendingNotificationActionResult.Unavailable;
        }
        if (IsExecuting || IsConnectionActionInProgress || ApproveCommand.IsRunning || RejectCommand.IsRunning)
            return Notifications.PendingNotificationActionResult.Busy;
        RevealRequest(item);
        if (!IsAvailable() || !ReferenceEquals(Selected, item))
            return Notifications.PendingNotificationActionResult.Unavailable;
        if (IsExecuting || IsConnectionActionInProgress || ApproveCommand.IsRunning || RejectCommand.IsRunning)
            return Notifications.PendingNotificationActionResult.Busy;
        await RejectCommand.ExecuteAsync(null);
        return item.State != "承認待ち" ? Notifications.PendingNotificationActionResult.Completed
            : Notifications.PendingNotificationActionResult.Unavailable;
    }

    private void TraceUnavailableNotification(InboxItem item)
    {
        var reason = _closing ? "closing" : !Requests.Contains(item) ? "missing_item" :
            !IsConnectionConfirmed ? "disconnected" : !ReferenceEquals(item.Transport, _transport) ? "transport_changed" :
            _connection is not { IsCancellationRequested: false } ? "connection_canceled" : "already_resolved";
        App.PendingRequestNotifications?.TraceDecision(reason);
    }

    private bool CanSendResult() => !_closing && !IsExecuting && !IsConnectionActionInProgress && IsConnectionConfirmed && Selected is { ResultText.Length: > 0, AllowsResultSharing: true } item && ReferenceEquals(item.Transport, _transport);

    [RelayCommand(CanExecute = nameof(CanSendResult))]
    private async Task SendResultAsync()
    {
        var item = Selected;
        if (item is null || !CanSendResult()) return;
        var text = BoundedReply(item.ResultText);
        IsExecuting = true;
        _activeItem = item;
        try
        {
            _execution = CancellationTokenSource.CreateLinkedTokenSource(_connection!.Token);
            CancelCommand.NotifyCanExecuteChanged();
            var token = _execution.Token;
            if (!await CheckAccessAsync(item, token)) return;
            if (ConfirmReplyAsync is null || !await ConfirmReplyAsync(item, text) || token.IsCancellationRequested) return;
            if (!await CheckAccessAsync(item, token)) return;
            await item.Transport.ReplyAsync(item.Request, text, token);
            item.IsResultBodySent = true;
            await AuditAsync("reply_sent", item.Request, item.ExecutionId);
            Status = DesktopText.Get("InboxResultSent");
        }
        catch (OperationCanceledException) { Status = DesktopText.Get("InboxResultSendCancelled"); }
        catch (Exception) { Status = DesktopText.Get("InboxResultSendFailed"); }
        finally { _execution?.Dispose(); _execution = null; _activeItem = null; IsExecuting = false; }
    }

    /// <summary>Records once per request why it waits for approval, so unexpected re-approvals can be traced.</summary>
    private async Task AuditApprovalRequiredAsync(InboxItem item, ApprovalCheck check, CancellationToken token)
    {
        if (check.Reason is null || !_approvalReasonsLogged.Add(item)) return;
        try
        {
            await _audit.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, "approval_required", null, item.Request.Provider,
                item.Request.ChannelId, item.Request.ThreadId) { ApprovalReason = check.Reason }, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
    }

    private static string? ProviderOf(IChatTransport transport) => transport switch
    {
        MattermostWebSocketTransport => "mattermost",
        SlackSocketModeTransport => "slack",
        DiscordGatewayTransport => "discord",
        _ => null
    };

    /// <summary>Records a connection lifecycle event. Audit failures never affect the connection itself.</summary>
    private async Task AuditConnectionAsync(string? provider, string kind, string detail)
    {
        if (provider is null) return;
        try { await _audit.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, kind, null, provider, "", "") { Detail = detail }); }
        catch (Exception) { }
    }

    /// <summary>Records an app-level event that is not tied to a chat conversation.</summary>
    private async Task AuditAppEventAsync(string kind, string detail)
    {
        try { await _audit.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, kind, null, "local", "", "") { Detail = detail }); }
        catch (Exception) { }
    }

    private Task AuditAsync(string kind, ChatRequest request, Guid? executionId, CancellationToken token = default) =>
        _audit.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, kind, executionId, request.Provider, request.ChannelId, request.ThreadId), token);

    // The receive path may backpressure on its bounded queue, but never waits for a disk write.
    private static ValueTask QueueReceivedAuditAsync(ReceivedAuditQueue queue, ChatRequest request, CancellationToken token)
    {
        var record = new AuditEvent(DateTimeOffset.UtcNow, "received", null, request.Provider,
            request.ChannelId, request.ThreadId);
        return queue.EnqueueAsync(record, token);
    }

    private void ReportReceivedAuditFailure(CancellationTokenSource connection)
    {
        void Report()
        {
            if (!ReferenceEquals(_connection, connection) || _closing) return;
            var warning = DesktopText.Get("InboxAuditSaveFailed");
            if (!Status.Contains(warning, StringComparison.Ordinal)) Status = (Status + " " + warning).Trim();
        }
        if (App.DispatcherQueue.HasThreadAccess) Report();
        else App.DispatcherQueue.TryEnqueue(Report);
    }

    private async Task<AppServerDecision> HandleApprovalAsync(InboxItem item, AppServerApproval approval, CancellationToken token)
    {
        if (!await CheckAccessAsync(item, token)) return AppServerDecision.Decline;
        var settings = Volatile.Read(ref _accessSettings);
        var decision = await _approvalBroker.RequestAsync(item.Transport, item.Request, approval, ServerApprovalHandler, token,
            publishToThread: settings?.ShareApprovalsInChat == true,
            canDecideInChat: async ct =>
            {
                var current = await _store.LoadAsync(ct);
                return current.ShareApprovalsInChat && ReferenceEquals(item.Transport, _transport) &&
                    HasAccess(current, item.Request, item.Settings);
            });
        if (decision == AppServerDecision.Accept && !await CheckAccessAsync(item, token)) return AppServerDecision.Decline;
        try { await AuditAsync(decision == AppServerDecision.Accept ? "approved" : "rejected", item.Request, item.ExecutionId, token); }
        catch (Exception) { return AppServerDecision.Decline; }
        return decision;
    }

    private static SessionKey CreateSessionKey(InboxItem item) => ChatSessionScope.Create(
        item.Request.Provider, item.Request.ChannelId, item.Request.ThreadId, item.Request.UserId,
        item.Request.Provider == "mattermost" ? item.Settings.MattermostServerUrl : null);

    private static bool HasAccess(BridgeSettings current, ChatRequest request, BridgeSettings received)
    {
        return CanReceive(current, request, received) && SameExecutionDefaults(current, received);
    }

    private static bool CanReceive(BridgeSettings current, ChatRequest request, BridgeSettings connected) =>
        !request.IsAccessRequest &&
        (ChatAccessPolicy.IsAllowedRequest(current, request.Provider, request.UserId, request.ChannelId, request.ThreadId, request.GuildId, request.IsDirectMessage) ||
            HasOneTimeAccess(current, request)) &&
        (request.Provider != "slack" || !request.IsDirectMessage || current.SlackAllowDirectMessages) &&
        (request.Provider != "mattermost" || current.MattermostAllowDirectMessages || string.Equals(current.MattermostChannelId, request.ChannelId, StringComparison.Ordinal)) &&
        ChatConnectionPolicy.Matches(request.Provider, current, connected);

    public async Task RefreshAccessAsync()
    {
        await _accessRefreshGate.WaitAsync();
        try
        {
            var settings = await _store.LoadAsync();
            var recoveringPermissions = HasPermissionsLoadError;
            HasPermissionsLoadError = false;
            if (!IsValidInboxWorkspacePath(settings.WorkspaceRoot) ||
                HasWorkspaceError && !await Task.Run(() => Directory.Exists(settings.WorkspaceRoot)))
            {
                ReportInvalidWorkspaceSettings();
                SetConnectReadiness(settings);
                return;
            }
            SetConnectReadiness(settings);
            if (ProgressNotice == DesktopText.Get("InboxFirstRequestNeedsApproval") &&
                ConnectionProvider is { } noticeProvider && !string.IsNullOrWhiteSpace(noticeProvider switch
                {
                    "mattermost" => settings.MattermostAllowedUserIds,
                    "discord" => settings.DiscordAllowedUserIds,
                    _ => settings.SlackAllowedUserIds
                }))
                ProgressNotice = "";
            var previous = Volatile.Read(ref _accessSettings);
            Volatile.Write(ref _accessSettings, settings);
            _approvalPreviewRevision++;
            if (HasWorkspaceError)
            {
                if (!HasTransportError)
                    Status = DesktopText.Get(IsConnectionConfirmed ? "InboxConnectedWaiting" :
                        IsConnected ? "InboxConnectingWaiting" : "InboxDisconnected");
                HasWorkspaceError = false;
            }
            if (previous is not null && SettingsAuditChanges.Describe(previous, settings) is { Count: > 0 } changes)
                await AuditAppEventAsync("settings_changed", string.Join(',', changes));
            if (_transport is IChatLiveAccessSettings live) live.UpdateAccessSettings(settings);
            if (_attachmentTransferActive && previous is not null && !SameAttachmentPolicy(previous, settings))
                RequestExecutionCancellation(CancellationReasons.AccessChanged);
            foreach (var item in Requests.Where(item => !HasAccess(settings, item.Request, item.Settings)))
            {
                if (item.State == "承認待ち") item.State = "許可取り消し・実行不可";
                item.ResultText = "";
            }
            if (_activeItem is { } active && !HasAccess(settings, active.Request, active.Settings))
                RequestExecutionCancellation(CancellationReasons.AccessChanged);
            if (IsConnected && _connectionSettings is { } connected && ConnectionProvider is { } provider &&
                !ChatConnectionPolicy.Matches(provider, settings, connected))
            {
                // Old credentials or a different server/channel must never remain a green,
                // apparently usable connection after the settings have been saved.
                IsConnectionConfirmed = false;
                _disconnectDetail = AuditCodes.DisconnectedSettingsChanged;
                await DisconnectCoreAsync();
                ReportConnectionError("InboxConnectionSettingsChanged");
                _pendingSettingsReconnect = recoveringPermissions ? null : provider;
            }
            else if (IsConnected)
            {
                if (previous is not null && !SameExecutionDefaults(previous, settings))
                    Status = DesktopText.Get("InboxExecutionSettingsChanged");
                await RefreshPendingApprovalPreviewsAsync(settings);
            }
        }
        catch (Exception)
        {
            ReportPermissionsLoadError();
        }
        finally { _accessRefreshGate.Release(); }
        _ = TryReconnectAfterSettingsChangeAsync();
        ApproveCommand.NotifyCanExecuteChanged();
        RejectCommand.NotifyCanExecuteChanged();
        SendResultCommand.NotifyCanExecuteChanged();
        SendAttachmentsCommand.NotifyCanExecuteChanged();
    }

    private async Task<bool> CheckAccessAsync(InboxItem item, CancellationToken token)
    {
        var settings = await _store.LoadAsync(token);
        Volatile.Write(ref _accessSettings, settings);
        var allowed = IsValidInboxWorkspacePath(settings.WorkspaceRoot) && HasAccess(settings, item.Request, item.Settings);
        if (allowed && item.ExecutionPolicyFingerprint is { } fingerprint)
        {
            var key = CreateSessionKey(item);
            var binding = await _sessions.FindExecutionBindingAsync(key, token);
            var effective = ConversationExecutionPolicy.GetEffectiveSettings(await _sessions.ApplyWorkspaceAsync(key, settings, token), binding);
            allowed = fingerprint == ConversationExecutionPolicy.GetFingerprint(key, effective);
            if (allowed && ReferenceEquals(_automaticallyApprovedItem, item))
                allowed = !await _sessions.RequiresApprovalAsync(key, effective, binding,
                    switchCommand: WorkspaceChatCommand.IsWorkspaceCommand(item.Prompt) || AgentChatCommand.TryParse(item.Prompt, out _), token: token);
        }
        if (allowed) return true;
        App.DispatcherQueue.TryEnqueue(() =>
        {
            item.State = "許可取り消し・実行不可";
            item.ResultText = "";
            Status = DesktopText.Get("InboxExecutionPausedSettingsChanged");
        });
        return false;
    }

    private async Task NotifyRequestAsync(InboxItem item, string message)
    {
        if (_closing || !IsConnectionConfirmed || !ReferenceEquals(item.Transport, _transport)) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await item.Transport.ReplyAsync(item.Request, message, timeout.Token);
        }
        catch (Exception) { Status += " " + DesktopText.Get("InboxStatusNoticeFailed"); }
    }

    private async Task NotifyConnectionAsync(IChatTransport transport, BridgeSettings settings, string message)
    {
        if (transport is not IChatConnectionNotifications notifications) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            // A save can finish before RefreshAccessAsync updates its in-memory
            // snapshot. Re-read the notice preference so turning it off takes
            // effect immediately, while retaining the active connection target.
            if (!(await _store.LoadAsync(timeout.Token)).PostConnectionNotice) return;
            await notifications.NotifyConnectionAsync(settings, message, timeout.Token);
        }
        catch (Exception) { if (!_closing) Status += " " + DesktopText.Get("InboxConnectionNoticeFailed"); }
    }

    private async Task FinishFailureAsync(ExecutionRecord record, string status, ChatRequest request,
        string? cancellationReason = null)
    {
        try
        {
            await _history.RecordAsync(record with { FinishedAt = record.FinishedAt ?? DateTimeOffset.UtcNow, Status = status });
            await _audit.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, status, record.Id, request.Provider,
                request.ChannelId, request.ThreadId) { CancellationReason = cancellationReason });
        }
        catch (Exception) { Status += " " + DesktopText.Get("InboxAuditSaveFailed"); }
    }

    private async Task<ExecutionRecord?> HandleExecutionExceptionAsync(
        InboxItem item, Exception exception, ExecutionRecord? record, bool terminalRecorded)
    {
        var diagnostic = ExecutionExceptionDiagnostic.Create(exception);
        var detail = diagnostic.Cause switch
        {
            ExecutionExceptionCause.AccessDenied => DesktopText.Get("InboxExecutionCauseAccessDenied"),
            ExecutionExceptionCause.WorkspaceUnavailable => DesktopText.Get("InboxExecutionCauseWorkspaceUnavailable"),
            ExecutionExceptionCause.RequiredFileUnavailable => DesktopText.Get("InboxExecutionCauseRequiredFileUnavailable"),
            ExecutionExceptionCause.InvalidData => DesktopText.Get("InboxExecutionCauseInvalidData"),
            ExecutionExceptionCause.Network => DesktopText.Get("InboxExecutionCauseNetwork"),
            ExecutionExceptionCause.Timeout => DesktopText.Get("InboxExecutionCauseTimeout"),
            ExecutionExceptionCause.ProcessStart => DesktopText.Get("InboxExecutionCauseProcessStart"),
            ExecutionExceptionCause.LocalStorage => DesktopText.Get("InboxExecutionCauseLocalStorage"),
            ExecutionExceptionCause.InvalidSettings => DesktopText.Get("InboxExecutionCauseInvalidSettings"),
            ExecutionExceptionCause.InvalidState => DesktopText.Get("InboxExecutionCauseInvalidState"),
            _ => ""
        };
        var diagnosticText = diagnostic.Cause == ExecutionExceptionCause.Unknown
            ? DesktopText.Get("InboxExecutionExceptionUnknown", diagnostic.ExceptionType, diagnostic.HResult)
            : DesktopText.Get("InboxExecutionExceptionDetails", detail, diagnostic.ExceptionType, diagnostic.HResult);
        var runningText = DesktopText.Get("InboxAgentRunning");
        item.FullOutput = BoundOutput(item.FullOutput == runningText || string.IsNullOrWhiteSpace(item.FullOutput)
            ? diagnosticText
            : diagnosticText + Environment.NewLine + Environment.NewLine + item.FullOutput);
        if (ExecutionExceptionDiagnostic.ShouldMarkExecutionError(record?.Status))
        {
            item.State = "実行／記録エラー";
            item.Usage = UsageUi.UsageSummaryFormatter.Format(null, null);
        }
        else if (record is { Status: "completed" or "failed" })
            item.State = record.Status == "completed" ? "完了" : $"失敗 ({record.ExitCode})";
        Status = DesktopText.Get("InboxExecutionRecordFailed");
        try
        {
            await _audit.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, "execution_exception",
                record?.Id ?? item.ExecutionId, item.Request.Provider, item.Request.ChannelId, item.Request.ThreadId)
            { ExecutionDiagnostic = diagnostic });
        }
        catch (Exception)
        {
            // Logging must not interrupt failure cleanup or replace the original diagnostic.
            Status += " " + DesktopText.Get("InboxAuditSaveFailed");
        }
        if (record is null || terminalRecorded) return record;
        var finalized = record with
        {
            FinishedAt = record.FinishedAt ?? DateTimeOffset.UtcNow,
            Status = record.Status == "running" ? "failed" : record.Status
        };
        await FinishFailureAsync(finalized, finalized.Status, item.Request);
        return finalized;
    }

    private static string ExtractReply(AgentRunResult result)
    {
        if (result.Claude is { } claude) return claude.FinalMessage ?? "";
        if (result.CliSession is { } cliSession) return cliSession.FinalMessage ?? "";
        var parsed = result.Codex ?? CodexOutputParser.Parse(result.Output);
        return parsed.FinalMessage ?? (parsed.HasEvents ? "" : result.Output);
    }

    private async Task ProcessPendingPoliciesAsync()
    {
        if (_processingPolicies || IsExecuting || IsConnectionActionInProgress || !IsConnectionConfirmed || _closing) return;
        _processingPolicies = true;
        try
        {
            await Task.Yield();
            if (IsExecuting || IsConnectionActionInProgress || !IsConnectionConfirmed || _closing) return;
            // New requests can arrive while an earlier execution awaits the CLI.
            // Take snapshots and serialize all automatic execution through the same command.
            foreach (var item in Requests.ToArray())
            {
                if (_closing || !IsConnectionConfirmed || IsExecuting || IsConnectionActionInProgress) break;
                if (item.State != "承認待ち" || _automaticallyAttempted.Contains(item)) continue;
                if (!await CheckAccessAsync(item, _connection?.Token ?? CancellationToken.None)) continue;
                var switchesConversation = WorkspaceChatCommand.IsWorkspaceCommand(item.Prompt) || AgentChatCommand.TryParse(item.Prompt, out _);
                var key = CreateSessionKey(item);
                var revision = _approvalPreviewRevision;
                var (effective, binding) = await ResolveApprovalPreviewAsync(key, await _store.LoadAsync());
                if (revision != _approvalPreviewRevision || item.State != "承認待ち" || ReferenceEquals(item, _activeItem)) continue;
                item.ApprovalPreviewSettings = effective;
                item.IsApprovalPreviewUnavailable = false;
                item.Workspace = effective.WorkspaceRoot;
                if (await _sessions.CheckApprovalAsync(key, effective, binding, switchCommand: switchesConversation) is { Required: true } check)
                {
                    await AuditApprovalRequiredAsync(item, check, CancellationToken.None);
                    NotifyPendingRequest(item);
                    continue;
                }
                if (IsConnectionActionInProgress) break;
                _automaticallyAttempted.Add(item);
                if (_notifiedRequests.Remove(item))
                {
                    // First-turn consent can authorize replies that arrived while it was pending.
                    // Resolve their obsolete approval toasts before starting them automatically.
                    item.State = "自動実行を準備";
                    item.State = "承認待ち";
                }
                if (IsConnectionActionInProgress) { _automaticallyAttempted.Remove(item); break; }
                if (!Requests.Contains(item) || !ReferenceEquals(item.Transport, _transport)) continue;
                RevealRequest(item);
                _automaticallyApprovedItem = item;
                try
                {
                    if (CanApprove()) await ApproveCommand.ExecuteAsync(null);
                    else _automaticallyAttempted.Remove(item);
                }
                finally { _automaticallyApprovedItem = null; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            Status = DesktopText.Get("InboxAutomaticExecutionPaused");
            foreach (var item in Requests.Where(item => item.State == "承認待ち"))
                NotifyPendingRequest(item);
        }
        finally
        {
            _processingPolicies = false;
            if (!_closing && !IsExecuting && !IsConnectionActionInProgress && IsConnectionConfirmed && Requests.Any(item => item.State == "承認待ち" &&
                !_notifiedRequests.Contains(item) && !_automaticallyAttempted.Contains(item)))
            {
                await Task.Yield();
                _ = ProcessPendingPoliciesAsync();
            }
        }
    }

    private async Task<(BridgeSettings Settings, SessionBinding? Binding)> ResolveApprovalPreviewAsync(
        SessionKey key, BridgeSettings settings)
    {
        var binding = await _sessions.FindExecutionBindingAsync(key);
        var workspace = await _sessions.ApplyWorkspaceAsync(key, settings);
        return (ConversationExecutionPolicy.GetEffectiveSettings(workspace, binding), binding);
    }

    private async Task RefreshPendingApprovalPreviewsAsync(BridgeSettings settings)
    {
        var pending = Requests.Where(item => item.State == "承認待ち" && !ReferenceEquals(item, _activeItem))
            .ToLookup(CreateSessionKey);
        foreach (var conversation in pending)
        {
            BridgeSettings? preview = null;
            try { (preview, _) = await ResolveApprovalPreviewAsync(conversation.Key, settings); }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
                UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // Approval will recheck the session. A preview failure alone must not revoke access.
            }
            foreach (var item in conversation.Where(item => item.State == "承認待ち" &&
                         !ReferenceEquals(item, _activeItem) && Requests.Contains(item)))
            {
                item.IsApprovalPreviewUnavailable = preview is null;
                item.ApprovalPreviewSettings = preview;
                if (preview is not null) item.Workspace = preview.WorkspaceRoot;
            }
        }
    }

    private static bool SameExecutionDefaults(BridgeSettings left, BridgeSettings right) =>
        left.WorkspaceRoot == right.WorkspaceRoot && left.AgentExecutable == right.AgentExecutable &&
        left.AgentArguments == right.AgentArguments && left.AgentMode == right.AgentMode && left.AgentProvider == right.AgentProvider &&
        left.AgentModel == right.AgentModel && left.AgentReasoningEffort == right.AgentReasoningEffort &&
        left.AgentPermissionMode == right.AgentPermissionMode && left.AllowAgentNetwork == right.AllowAgentNetwork &&
        left.TrustedWorkspaceRoots == right.TrustedWorkspaceRoots && left.ChatApprovalMode == right.ChatApprovalMode &&
        left.ChatResultMode == right.ChatResultMode && left.ChatFollowUpMode == right.ChatFollowUpMode && left.ShareApprovalsInChat == right.ShareApprovalsInChat &&
        left.ShareAgentQuestionsInChat == right.ShareAgentQuestionsInChat;

    private static string BoundedReply(string text) => text.Length > 4000
        ? text[..4000] + Environment.NewLine + DesktopText.Get("InboxLongTextTruncated") : text;

    private static string BoundOutput(string text)
    {
        if (text.Length <= MaxDisplayedOutputCharacters) return text;
        var suffix = Environment.NewLine + DesktopText.Get("InboxOutputDisplayTruncated");
        return text[..(MaxDisplayedOutputCharacters - suffix.Length)] + suffix;
    }

    private static string ApprovalLabel(string mode) => mode switch { "auto" => DesktopText.Get("Auto"), "first" => DesktopText.Get("AtStartupOnly"), _ => DesktopText.Get("EveryTime") };
    private static string ResultLabel(string mode) => mode switch { "auto" => DesktopText.Get("AutoReply"), "none" => DesktopText.Get("NoSharing"), _ => DesktopText.Get("ManualShareShort") };
    private static string PermissionLabel(string mode) => mode switch
    {
        "read-only" => DesktopText.Get("ReadAndPlanOnly"), "workspace-write" => DesktopText.Get("AutoAllowEdits"),
        "full-access" => DesktopText.Get("FullAccess"), "ask" => DesktopText.Get("AskPerAction"), _ => DesktopText.Get("CliDefault")
    };

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (CanCancel()) RequestExecutionCancellation(CancellationReasons.UserApp);
    }

    private void RequestExecutionCancellation(string reason)
    {
        var cancellation = _execution;
        if (cancellation is null) return;
        // The first reason wins. Record it even when the execution is already stopping: a dropped connection cancels
        // the linked execution token before this call, and the reason must not be lost.
        _executionCancellationReason ??= reason;
        if (cancellation.IsCancellationRequested) return;
        cancellation.Cancel();
        if (_activeItem is { } active)
            active.LiveOutput.IsCancellationPending = true;
        CancelCommand.NotifyCanExecuteChanged();
    }

    public void Close()
    {
        if (_closing) return;
        _searchDebounce?.Cancel();
        _searchDebounce?.Dispose();
        _searchDebounce = null;
        FlushConversationRefresh();
        _closing = true;
        _connectionActionsLifetime.Cancel();
        _nameLookupCancellation.Cancel();
        CloseAvatars();
        IsConnectionConfirmed = false;
        RequestExecutionCancellation(CancellationReasons.AppClosing);
        _connection?.Cancel();
        foreach (var item in Requests) item.LiveOutput.Dispose();
        _emptyLiveOutput.Dispose();
    }

    internal async Task WaitForConnectionShutdownAsync()
    {
        foreach (var command in new[] { ConnectMattermostCommand, ConnectSlackCommand, ConnectDiscordCommand, ReconnectCommand, DisconnectCommand })
            if (command.ExecutionTask is { } action) await action;
        if (_receiveTask is { } receive) await receive;
        if (_conversationRestoreTask is { } restore) await restore;
        await _conversationSaveTask;
        await _nameLookupTask;
    }
}

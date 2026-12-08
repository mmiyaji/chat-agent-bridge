using System.Collections.ObjectModel;
using System.Globalization;
using ChatAgentBridge.Core;
using ChatAgentBridge.Core.History;
using ChatAgentBridge.Core.Sessions;
using ChatAgentBridge.Transports;
using ChatAgentBridge_Desktop.Inbox;
using ChatAgentBridge_Desktop.Localization;
using ChatAgentBridge_Desktop.UsageUi;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatAgentBridge_Desktop.History;

public sealed record ModelExecutionSelection(string? Model, string? ReasoningEffort);
public sealed record SessionPolicySelection(string? ChatApprovalMode, string? ChatResultMode, string? AgentPermissionMode);

/// <summary>Chat names for an execution, resolved through the saved conversation it belongs to.</summary>
public sealed record ExecutionChatInfo(string Conversation, string User, SessionKey Session);

public sealed record ExecutionHistoryRow(ExecutionRecord Record, ExecutionChatInfo? Chat = null, RunColumnLayout? Columns = null, string? UserName = null)
{
    public RunColumnLayout ColumnLayout => Columns ?? RunColumnLayout.Default;
    public string Started => Record.StartedAt.ToLocalTime().ToString("g");
    public string StartedCompact => HistoryFormat.CompactTime(Record.StartedAt);
    public bool HasChatNames => Chat is not null || Record.Source == "local";
    public string ConversationCell => Chat?.Conversation ?? (Record.Source == "local"
        ? DesktopText.Get("HistoryThisPc")
        : DesktopText.Get("HistoryChatIdShort", HistoryFormat.ShortId(Record.ChannelId)));
    public string UserCell => Record.Source == "local" ? DesktopText.Get("HistoryThisPc") :
        HistoryFormat.UserIdentity(Chat?.User ?? UserName, Record.UserId);
    public string StatusTone => Record.Status switch
    {
        "running" => "running",
        "completed" => "success",
        "failed" => "error",
        "interrupted" => "warning",
        "cancelled" => "stopped",
        _ => "neutral"
    };
    public string ModelCell => !string.IsNullOrWhiteSpace(Record.Usage?.Model) ? Record.Usage!.Model! :
        Record.AgentModel ?? DesktopText.Get("DefaultModel");
    public TimeSpan? Duration => Record.FinishedAt is { } finished && finished >= Record.StartedAt ? finished - Record.StartedAt : null;
    public string DurationCell => Record.Status == "running" ? DesktopText.Get("HistoryExecutionRunning") : HistoryFormat.Duration(Duration);
    public long? TokenTotal => Record.Usage is not { } usage ? null :
        usage.TotalInputTokens is null && usage.OutputTokens is null ? null : (usage.TotalInputTokens ?? 0) + (usage.OutputTokens ?? 0);
    public string TokensCell => TokenTotal?.ToString("N0") ?? "—";
    public string RowLabel => $"{StartedCompact} · {ConversationCell} · {UserCell} · {Status} · {ModelCell} · {DurationCell} · {TokensCell}";
    public string DrawerTitle => $"{Started} · {Source} · {Status}";
    public string DrawerFacts => DesktopText.Get("HistoryRunFacts", DurationCell, ModelCell, TokensCell);
    public string SessionListLabel => $"{StartedCompact} · {Status} · {TokensCell}";
    public bool HasSession => Chat is not null;
    internal string SearchIndex => string.Join("\n", ConversationCell, UserCell, Record.UserId, Record.ChannelId, Record.ThreadId,
        Source, Status, ModelCell, Record.Id, Record.SessionId);
    public string Source => SourceLabel(Record.Source);
    public string Status => Record.HistorySaveDiagnostic is null
        ? ExecutionStatus
        : DesktopText.Get("HistoryExecutionSaveRecovered", ExecutionStatus);
    private string ExecutionStatus => Record.Status switch
    {
        "running" => DesktopText.Get("HistoryExecutionRunning"),
        "completed" => DesktopText.Get("HistoryExecutionCompleted"),
        "failed" => DesktopText.Get("HistoryExecutionFailed"),
        "cancelled" => DesktopText.Get("HistoryExecutionCancelled"),
        "interrupted" => DesktopText.Get("HistoryExecutionInterrupted"),
        _ => Record.Status
    };
    public string Summary => $"{Started} · {Source} · {Status}";
    public string ExecutionIdentifier => DesktopText.Get("AuditExecutionIdentifier", Record.Id);
    public string Workspace => DesktopText.Get("HistoryWorkspace", Record.WorkspaceRoot);
    public string Session => DesktopText.Get("HistorySessionId", Record.SessionId ?? "—");
    public string Model => DesktopText.Get("HistoryModel", Record.AgentModel ?? DesktopText.Get("DefaultModel"));
    public string ReasoningEffort => DesktopText.Get("HistoryReasoning", Record.AgentReasoningEffort ?? DesktopText.Get("CliDefault"));
    public string Usage => UsageSummaryFormatter.Format(Record.Usage, Record.Metrics);
    public string Identifiers => DesktopText.Get("HistoryExecutionConversation", Record.ChannelId, Record.ThreadId, UserCell);
    public string IdentifiersHeading => DesktopText.Get("HistoryIdentifiersHeading");

    internal static string SourceLabel(string source) => source switch
    {
        "local" => DesktopText.Get("Local"),
        "slack" => "Slack",
        "mattermost" => "Mattermost",
        "discord" => "Discord",
        _ => string.IsNullOrWhiteSpace(source) ? DesktopText.Get("UnknownProvider") : source
    };
}

public sealed record AuditHistoryRow(AuditEvent Record, AuditColumnLayout Columns, string? ChatLabel = null,
    string? UserName = null)
{
    public string Timestamp => Record.Timestamp.ToLocalTime().ToString("g");
    public string Time => Record.Timestamp.ToLocalTime().ToString("HH:mm:ss");
    /// <summary>The event label followed by its short detail code, if any (approval method, reason, failure category...).</summary>
    public string Kind => DetailText is { } detail ? $"{BaseKind} ({detail})" : BaseKind;

    private string? DetailText => Record.CancellationReason ?? Record.Detail ??
        (Record.Failure is { } failure ? failure.ExitCode is { } code ? $"{failure.Category}:{code}" : failure.Category : null) ??
        (Record.Execution is { } context ? $"{context.Provider}/{context.PermissionMode}/{context.ApprovalMode}" : null);

    private string BaseKind => Record.Kind switch
    {
        "connected" => DesktopText.Get("AuditConnected"),
        "reconnecting" => DesktopText.Get("AuditReconnecting"),
        "connection_lost" => DesktopText.Get("AuditConnectionLost"),
        "disconnected" => DesktopText.Get("AuditDisconnected"),
        "app_started" => DesktopText.Get("AuditAppStarted"),
        "app_stopped" => DesktopText.Get("AuditAppStopped"),
        "settings_changed" => DesktopText.Get("AuditSettingsChanged"),
        "received" => DesktopText.Get("AuditReceived"),
        "follow_up_applied" => DesktopText.Get("AuditFollowUpApplied"),
        "follow_up_uncertain" => DesktopText.Get("AuditFollowUpUncertain"),
        "approved" => DesktopText.Get("AuditApproved"),
        "rejected" => DesktopText.Get("AuditRejected"),
        "started" => DesktopText.Get("AuditStarted"),
        "completed" => DesktopText.Get("AuditCompleted"),
        "failed" or "execution_exception" => DesktopText.Get("AuditFailed"),
        "cancelled" => DesktopText.Get("AuditCancelled"),
        "reply_failed" => DesktopText.Get("AuditReplyFailed"),
        "reply_sent" => DesktopText.Get("AuditReplySent"),
        "attachment_approved" => DesktopText.Get("AuditAttachmentApproved"),
        "attachment_sent" => DesktopText.Get("AuditAttachmentSent"),
        "attachment_failed" => DesktopText.Get("AuditAttachmentFailed"),
        "detached" => DesktopText.Get("AuditDetached"),
        "workspace_changed" => DesktopText.Get("AuditWorkspaceChanged"),
        "model_changed" => DesktopText.Get("AuditModelChanged"),
        "agent_changed" => DesktopText.Get("AgentSwitchCompleted"),
        "approval_required" => DesktopText.Get("AuditApprovalRequired", Record.ApprovalReason ?? ""),
        "access_requested" => DesktopText.Get("AuditAccessRequested", AccessSubject),
        "access_allowed" => DesktopText.Get("AuditAccessAllowed", AccessSubject, AccessActor),
        "access_allowed_once" => DesktopText.Get("AuditAccessAllowedOnce", AccessSubject, AccessActor),
        "access_denied" => DesktopText.Get("AuditAccessDenied", AccessSubject, AccessActor),
        "allowed_user_added" => DesktopText.Get("AuditAllowedUserAdded", AccessSubject, AccessActor),
        "allowed_user_removed" => DesktopText.Get("AuditAllowedUserRemoved", AccessSubject, AccessActor),
        _ => DesktopText.Get("AuditOther")
    };
    public string FilterKind => Record.Kind is "execution_exception" ? "failed" : Record.Kind;
    public string FilterKindLabel => AuditEvent.IsAccessKind(Record.Kind) || Record.Kind == "approval_required" ? DesktopText.Get($"AuditFilter_{Record.Kind}") : BaseKind;
    public string AccessSubject => Record.Access is not { } access ? "" :
        HistoryFormat.UserIdentity(string.IsNullOrWhiteSpace(access.DisplayName) ? UserName : access.DisplayName, access.UserId);
    private string AccessActor => string.IsNullOrWhiteSpace(Record.Access?.Actor) ? DesktopText.Get("AuditAccessUnknownActor") : Record.Access!.Actor;
    public string Source => Record.Source switch
    {
        "local" => DesktopText.Get("Local"),
        "slack" => "Slack",
        "mattermost" => "Mattermost",
        "discord" => "Discord",
        _ => DesktopText.Get("UnknownProvider")
    };
    public string Summary => $"{Timestamp} · {Source} · {Kind}";
    public string TimeCompact => HistoryFormat.CompactTime(Record.Timestamp);
    public bool HasChatNames => ChatLabel is not null || Record.Source == "local";
    public string Conversation => ChatLabel ?? (Record.Source == "local" ? DesktopText.Get("HistoryThisPc") :
        DesktopText.Get("HistoryChatIdShort", HistoryFormat.ShortId(Record.ChannelId)));
    public string ActionCell => AuditEvent.IsAccessKind(Record.Kind) ? FilterKindLabel : Kind;
    public string ContextCell => AuditEvent.IsAccessKind(Record.Kind) ? AccessSubject : Conversation;
    internal string SearchIndex => string.Join("\n", Kind, Source, Conversation, Record.ChannelId, Record.ThreadId,
        Record.Access?.UserId, Record.Access?.DisplayName, UserName, Record.Access?.Actor, Record.ExecutionId);
    public string Identifiers => DesktopText.Get("HistoryAuditConversation", Record.ChannelId, Record.ThreadId);
    public bool HasExecutionIdentifier => Record.ExecutionId is not null;
    public string ExecutionIdentifier => DesktopText.Get("AuditExecutionIdentifier", Record.ExecutionId);
    public bool HasDiagnostic => Record.ExecutionDiagnostic is not null;
    public string Diagnostic => Record.ExecutionDiagnostic is { } diagnostic
        ? DesktopText.Get("AuditDiagnosticCode", diagnostic.HResult, diagnostic.ExceptionType)
        : "";
}

public sealed record SessionHistoryRow(SessionBinding Binding, int ExecutionCount = 0,
    string? LatestExecutionStatus = null, string? LatestExecutedModel = null, ChatIdentityLabels? ChatLabels = null)
{
    public string Provider => Binding.Key.Provider switch
    {
        "mattermost" => "Mattermost",
        "slack" => "Slack",
        "discord" => "Discord",
        "local" => DesktopText.Get("Local"),
        _ => DesktopText.Get("UnknownProvider")
    };
    public string ChannelId => Binding.Key.ChannelId;
    public string ThreadId => Binding.Key.ThreadId;
    public string Workspace => Binding.WorkspaceRoot;
    public string Agent => Binding.NextAgentProvider is { } next ? DesktopText.Get("AgentSwitchPending", next) : Binding.HasLocalCodexProvenance() || Binding.AgentArguments == "app-server"
        ? "Codex App Server"
        : Binding.HasLocalClaudeProvenance() ? "Claude Code"
        : Binding.HasLocalQwenProvenance() ? "Qwen Code"
        : $"{Binding.AgentExecutable} {Binding.AgentArguments}".Trim();
    public string SessionId => Binding.SessionId;
    public string UserId => Binding.Key.UserId ?? DesktopText.Get("LegacyUnknownOwner");
    public string UserIdentity => HistoryFormat.UserIdentity(UserLabel, UserId);
    public string Origin => Binding.Key.Origin ?? DesktopText.Get("HistoryUnknownOrigin");
    public string WorkspaceName => Path.GetFileName(Binding.WorkspaceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } name
        ? name : Binding.WorkspaceRoot;
    public string ConversationLabel => $"{ListTitle}\n{ListIdentity}\n{ListLocation}";
    public string Conversation => ConversationLabel;
    public string ListConversation => $"{UserLabel} · {ListLocation}";
    public string ListActivity => $"{SiteLabel} · {ActivitySummary}";
    public string ListTooltip => $"{ListTitle}\n{ListIdentity}\n{ListLocation}\n{ListContext}\n{ActivitySummary}\n{UpdatedTooltip}";
    public string ListTitle => string.IsNullOrWhiteSpace(Binding.DisplayName) ? WorkspaceName : Binding.DisplayName;
    public string ListIdentity => $"{SiteLabel} · {UserLabel}";
    public string SiteLabel => ChatLabels?.SiteName is { Length: > 0 } site && site != Provider ? $"{Provider} / {site}" : Provider;
    public string UserLabel => Binding.Key.Provider == "local" ? DesktopText.Get("HistoryThisPc") :
        ChatLabels?.UserName is { Length: > 0 } name ? name : DesktopText.Get("HistoryUserNameUnavailable");
    public string ListContext => DesktopText.Get("HistoryConversationContext", WorkspaceName, AgentModelSummary);
    public string ListLocation => Binding.Key.Provider == "local" ? DesktopText.Get("HistoryThisPc") :
        ChatLabels?.IsDirectMessage == true ? DesktopText.Get("HistoryDirectMessage") :
        ChatLabels?.ChannelName is { Length: > 0 } channel ? $"#{channel.TrimStart('#')}" : DesktopText.Get("HistoryChannelNameUnavailable");
    public override string ToString() => $"{ListTitle} · {ListIdentity} · {ListLocation} · {ListContext} · {ActivitySummary} · {Updated}";
    public string AgentAndSession => $"{Agent} / {SessionId}";
    public string ModelOverride => Binding.Model ?? string.Empty;
    public string AgentModelSummary => Binding.NextAgentProvider is { } next ? DesktopText.Get("AgentSwitchPending", next) : DesktopText.Get("HistoryAgentModelSummary", AgentLabel,
        !string.IsNullOrWhiteSpace(Binding.Model) ? Binding.Model :
        !string.IsNullOrWhiteSpace(LatestExecutedModel) ? LatestExecutedModel : DesktopText.Get("DefaultModel"));
    public string ActivitySummary => ExecutionCount == 0
        ? DesktopText.Get("HistoryConversationNoRuns")
        : DesktopText.Get("HistoryActivitySummary", ExecutionStatusLabel(LatestExecutionStatus), ExecutionCount);
    public string StatusGlyph => LatestExecutionStatus switch
    {
        "completed" => "\uE73E",
        "failed" => "\uE783",
        "cancelled" => "\uE711",
        "running" => "\uE895",
        "interrupted" => "\uE7BA",
        _ => string.Empty
    };
    public string StatusTone => LatestExecutionStatus switch
    {
        "running" => "running",
        "completed" => "success",
        "failed" => "error",
        "interrupted" => "warning",
        "cancelled" => "stopped",
        _ => "neutral"
    };
    public string Model => string.IsNullOrWhiteSpace(Binding.Model)
        ? DesktopText.Get("HistoryNextModelDefault")
        : DesktopText.Get("HistoryNextModel", Binding.Model);
    public string ReasoningEffort => DesktopText.Get("HistoryNextReasoning", Binding.ReasoningEffort ?? DesktopText.Get("InheritAgentEffort"));
    public string ExecutionPolicy => DesktopText.Get("HistoryExecutionPolicy", PolicyLabel(Binding.ChatApprovalMode, DesktopText.Get("AskEveryTime"), "first", DesktopText.Get("AskFirstTime"), "auto", DesktopText.Get("AutoApprove")), PolicyLabel(Binding.ChatResultMode, DesktopText.Get("ManualShare"), "auto", DesktopText.Get("AutoShare"), "none", DesktopText.Get("NoSharing")), PermissionLabel(Binding.AgentPermissionMode));
    public string Updated => Binding.UpdatedAt.ToLocalTime().ToString("g");
    public string UpdatedCompact
    {
        get
        {
            var local = Binding.UpdatedAt.ToLocalTime();
            return local.Date == DateTime.Now.Date
                ? DesktopText.Get("HistoryUpdatedToday", local.ToString("HH:mm", CultureInfo.CurrentCulture))
                : local.ToString("M/d HH:mm", CultureInfo.CurrentCulture);
        }
    }
    public string UpdatedTooltip => DesktopText.Get("HistoryUpdatedTooltip", Binding.UpdatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
    // Rows are immutable records (copied with `with`), so derived values are cached
    // per instance outside the record to keep generated equality unchanged. The culture
    // is part of the key because the labels are localized.
    private sealed record DerivedValues(string Culture, string SearchIndex, string WorkspaceFullPath);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SessionHistoryRow, DerivedValues> DerivedCache = new();

    private DerivedValues Derived
    {
        get
        {
            var culture = CultureInfo.CurrentUICulture.Name;
            if (DerivedCache.TryGetValue(this, out var cached) && cached.Culture == culture) return cached;
            var computed = new DerivedValues(culture, BuildSearchIndex(), Path.GetFullPath(Workspace));
            DerivedCache.AddOrUpdate(this, computed);
            return computed;
        }
    }
    public string SearchIndex => Derived.SearchIndex;
    internal string WorkspaceFullPath => Derived.WorkspaceFullPath;
    private string BuildSearchIndex() => string.Join("\n", Binding.DisplayName, Provider, SiteLabel, UserLabel, ListLocation, ChannelId, ThreadId, UserId, WorkspaceName, Workspace,
        SessionId, AgentLabel, ModelOverride, LatestExecutedModel, ReasoningEffort, ExecutionPolicy, Origin);

    private string AgentLabel
    {
        get
        {
            if (Binding.HasLocalCodexProvenance() || string.Equals(Binding.AgentArguments, "app-server", StringComparison.Ordinal)) return "Codex App Server";
            if (Binding.HasLocalClaudeProvenance()) return "Claude Code";
            if (Binding.HasLocalQwenProvenance()) return "Qwen Code";
            var provider = ConversationAgentService.ProviderOf(Binding);
            if (provider is not null)
                return provider switch
                {
                    AgentProfile.Codex => "Codex", AgentProfile.Claude => "Claude Code",
                    AgentProfile.Gemini => "Gemini CLI", AgentProfile.GitHubCopilot => "GitHub Copilot CLI", AgentProfile.Antigravity => "Antigravity CLI", AgentProfile.Kiro => "Kiro CLI", AgentProfile.Qwen => "Qwen Code", AgentProfile.Kimi => "Kimi Code CLI", AgentProfile.Muse => "Muse Code CLI", _ => provider
                };
            var leaf = Path.GetFileName(Binding.AgentExecutable.Trim().Trim('"'));
            var name = Path.GetFileNameWithoutExtension(leaf);
            return string.IsNullOrWhiteSpace(name) ? DesktopText.Get("CustomCliName") : name;
        }
    }

    private static string ExecutionStatusLabel(string? status) => status switch
    {
        "running" => DesktopText.Get("HistoryExecutionRunning"),
        "completed" => DesktopText.Get("HistoryExecutionCompleted"),
        "failed" => DesktopText.Get("HistoryExecutionFailed"),
        "cancelled" => DesktopText.Get("HistoryExecutionCancelled"),
        "interrupted" => DesktopText.Get("HistoryExecutionInterrupted"),
        _ => DesktopText.Get("UnknownProvider")
    };

    private static string PolicyLabel(string? value, string defaultLabel, string keyOne, string labelOne, string keyTwo, string labelTwo) =>
        value is null ? DesktopText.Get("GlobalSetting") : value == keyOne ? labelOne : value == keyTwo ? labelTwo : defaultLabel;
    internal static string PermissionLabel(string? value) => value switch
    {
        null => DesktopText.Get("GlobalSetting"), "read-only" => DesktopText.Get("ReadAndPlanOnly"), "workspace-write" => DesktopText.Get("AutoAllowWorkspaceEdits"),
        "full-access" => DesktopText.Get("FullAccess"), "ask" => DesktopText.Get("AskPerAction"), _ => DesktopText.Get("CliDefault")
    };
}

public sealed partial class HistoryPageViewModel : ObservableObject
{
    private readonly ExecutionHistoryStore _executionStore = new();
    private readonly AuditStore _auditStore = new();
    private readonly SessionStore _sessionStore = new();
    private readonly SettingsStore _settingsStore = new();

    public ObservableCollection<ExecutionHistoryRow> Executions { get; } = [];
    public ObservableCollection<AuditHistoryRow> AuditEvents { get; } = [];
    public ObservableCollection<SessionHistoryRow> Sessions { get; } = [];
    public BatchObservableCollection<SessionHistoryRow> FilteredSessions { get; } = [];
    public ObservableCollection<string> WorkspaceFilters { get; } = [DesktopText.Get("HistoryWorkspaceAll")];
    public ObservableCollection<string> SessionSortOptions { get; } =
        [DesktopText.Get("HistorySortRecent"), DesktopText.Get("HistorySortName"), DesktopText.Get("HistorySortUsage")];
    public ObservableCollection<string> ProviderFilters { get; } = [DesktopText.Get("HistoryProviderAll"), "Slack", "Mattermost", "Discord", DesktopText.Get("Local")];
    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string ProviderFilter { get; set; } = DesktopText.Get("HistoryProviderAll");
    [ObservableProperty] public partial string WorkspaceFilter { get; set; } = DesktopText.Get("HistoryWorkspaceAll");
    [ObservableProperty] public partial string SessionSort { get; set; } = DesktopText.Get("HistorySortRecent");
    [ObservableProperty] public partial bool IsNarrow { get; set; }
    [ObservableProperty] public partial bool HasExecutions { get; set; }
    [ObservableProperty] public partial bool HasSessions { get; set; }
    [ObservableProperty] public partial bool HasFilteredSessions { get; set; }
    [ObservableProperty] public partial bool HasAuditEvents { get; set; }
    [ObservableProperty] public partial bool IsHistoryLoadSuccessful { get; set; }
    [ObservableProperty] public partial bool IsRefreshing { get; set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DetachSelectedSessionCommand)), NotifyCanExecuteChangedFor(nameof(EditSelectedSessionModelCommand)), NotifyCanExecuteChangedFor(nameof(EditSelectedSessionPolicyCommand)), NotifyCanExecuteChangedFor(nameof(RenameSelectedSessionCommand)), NotifyCanExecuteChangedFor(nameof(SwitchSelectedAgentCommand))]
    public partial SessionHistoryRow? SelectedSession { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RefreshCommand)), NotifyCanExecuteChangedFor(nameof(DetachSelectedSessionCommand)), NotifyCanExecuteChangedFor(nameof(EditSelectedSessionModelCommand)), NotifyCanExecuteChangedFor(nameof(EditSelectedSessionPolicyCommand)), NotifyCanExecuteChangedFor(nameof(RenameSelectedSessionCommand)), NotifyCanExecuteChangedFor(nameof(ClearSessionFiltersCommand)), NotifyCanExecuteChangedFor(nameof(SwitchSelectedAgentCommand))]
    public partial bool IsBusy { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string Status { get; set; } = DesktopText.Get("HistoryLoading");
    /// <summary>The status line only takes space while it has a message.</summary>
    public bool HasStatus => !string.IsNullOrEmpty(Status);

    public Func<SessionHistoryRow, Task<bool>>? ConfirmDetachAsync { get; set; }
    public Func<SessionHistoryRow, BridgeSettings, Task<ModelExecutionSelection?>>? EditSessionModelAsync { get; set; }
    public Func<SessionHistoryRow, BridgeSettings, Task<SessionPolicySelection?>>? EditSessionPolicyAsync { get; set; }
    public Func<SessionHistoryRow, Task<string?>>? RenameSessionAsync { get; set; }
    public Func<SessionHistoryRow, IReadOnlyList<AgentConnectionProfile>, ConversationSummary?, Task<AgentSwitchSelection?>>? ChooseAgentSwitchAsync { get; set; }

    public string ConversationsTabTitle => DesktopText.Get(IsNarrow ? "ActivityChatsTabCompact" : "HistoryConversationsTab", Sessions.Count);
    public string ExecutionsTabTitle => DesktopText.Get(IsNarrow ? "ActivityRunsTabCompact" : "HistoryExecutionsTab", _activityRecords.Count);
    public string AuditTabTitle => DesktopText.Get("HistoryAuditTab", AuditEvents.Count);
    public string SearchLabel => DesktopText.Get("HistorySearchLabel");
    public string SearchPlaceholder => DesktopText.Get("HistorySearchPlaceholder");
    public string ProviderLabel => DesktopText.Get("HistoryProviderLabel");
    public string FiltersLabel => DesktopText.Get("HistoryFilters");
    public string CloseFiltersLabel => DesktopText.Get("Close");
    public string WorkspaceFilterLabel => DesktopText.Get("HistoryWorkspaceFilterLabel");
    public string SortLabel => DesktopText.Get("HistorySortLabel");
    public string ShowSelectedSessionLabel => DesktopText.Get("HistoryShowSelectedSession");
    public string ClearSessionFiltersLabel => DesktopText.Get("HistoryClearSessionFilters");
    public string RenameSessionLabel => DesktopText.Get("HistoryRenameSession");
    public bool HasSessionFilters => !string.IsNullOrWhiteSpace(SearchQuery) ||
        !string.Equals(ProviderFilter, DesktopText.Get("HistoryProviderAll"), StringComparison.Ordinal) ||
        !string.Equals(WorkspaceFilter, DesktopText.Get("HistoryWorkspaceAll"), StringComparison.Ordinal);
    public string SessionResultSummary => DesktopText.Get("HistorySessionResults", FilteredSessions.Count, Sessions.Count);
    public string SessionListEmptyText => Sessions.Count == 0 ? DesktopText.Get("HistoryNoSessions") : DesktopText.Get("HistoryNoSessionMatches");
    public string SessionListEmptyHeading => DesktopText.Get(Sessions.Count == 0
        ? "HistoryEmptySessionListHeading"
        : "HistoryEmptySessionMatchesHeading");
    public string SessionListEmptyDescription => DesktopText.Get(Sessions.Count == 0
        ? "HistoryEmptySessionListDescription"
        : "HistoryEmptySessionMatchesDescription");
    public bool ShowEmptySessionList => IsHistoryLoadSuccessful && !IsBusy && !HasFilteredSessions;
    public bool ShowSessionFilterEmptyAction => ShowEmptySessionList && HasSessionFilters;
    public bool ShowSessionFilterHeaderClearButton => HasSessionFilters && HasFilteredSessions;
    public string SelectedSessionTitle => SelectedSession?.ListTitle ?? DesktopText.Get("HistorySelectConversation");
    public string NoSessionSelectedText => DesktopText.Get("HistorySelectConversationHint");
    public string SessionDetailEmptyHeading => DesktopText.Get("HistoryEmptySessionDetailHeading");
    public string SessionDetailEmptyDescription => DesktopText.Get("HistoryEmptySessionDetailDescription");
    public bool ShowEmptySessionDetail => IsHistoryLoadSuccessful && !IsBusy && !HasSelectedSession;
    public string ChannelIdLabel => DesktopText.Get("HistoryChannelIdLabel");
    public string ThreadIdLabel => DesktopText.Get("HistoryThreadIdLabel");
    public string UserIdLabel => DesktopText.Get("HistoryUserIdLabel");
    public string OriginLabel => DesktopText.Get("HistoryOriginLabel");
    public string WorkspacePathLabel => DesktopText.Get("HistoryWorkspacePathLabel");
    public string AgentLabel => DesktopText.Get("HistoryAgentLabel");
    public string SessionIdLabel => DesktopText.Get("HistorySessionIdLabel");
    public string BackToConversationsLabel => DesktopText.Get("HistoryBackToConversations");
    public string ContinueInOriginalThreadHint => DesktopText.Get("HistoryContinueInOriginalThread");
    public string ConversationHeading => DesktopText.Get("HistoryConversationHeading");
    public string RuntimeHeading => DesktopText.Get("HistoryRuntimeHeading");
    public string PolicyHeading => DesktopText.Get("HistoryPolicyHeading");
    public string IdentifiersHeading => DesktopText.Get("HistoryIdentifiersHeading");
    public string IdentifiersSummary => SelectedSession is { } selected
        ? $"{IdentifiersHeading} · {CompactSummaryPart(selected.UserLabel)} · {CompactSummaryPart(selected.ListLocation)}"
        : IdentifiersHeading;
    public string ActionsHeading => DesktopText.Get("HistoryActionsHeading");
    public string EditModelLabel => DesktopText.Get("HistoryEditNextModel");
    public string SwitchAgentLabel => DesktopText.Get("AgentSwitchTitle");
    public string EditPolicyLabel => DesktopText.Get("HistoryEditPolicy");
    public string StartFreshLabel => DesktopText.Get("HistoryStartFresh");
    public string OpenAgentSettingsLabel => DesktopText.Get("HistoryOpenAgentSettings");
    private static string CompactSummaryPart(string value) => value.Length > 28 ? $"{value[..25]}…" : value;
    public string NoExecutionsText => DesktopText.Get("HistoryNoExecutions");
    public string NoAuditText => DesktopText.Get("HistoryNoAudit");
    public string ExecutionEmptyHeading => DesktopText.Get(_activityRecords.Count == 0 ? "HistoryExecutionEmptyHeading" :
        HasExecutionDayFilter ? "HistoryNoExecutionsForDayHeading" : "HistoryNoRecordMatchesHeading");
    public string ExecutionEmptyDescription => DesktopText.Get(_activityRecords.Count == 0 ? "HistoryExecutionEmptyDescription" :
        HasExecutionDayFilter ? "HistoryNoExecutionsForDayDescription" : "HistoryNoRecordMatchesDescription");
    public string AuditEmptyDescription => DesktopText.Get("HistoryAuditEmptyDescription");
    public string ClearExecutionDayFilterLabel => DesktopText.Get("HistoryClearExecutionDayFilter");

    partial void OnHasExecutionsChanged(bool value) => NotifyEmptyHistoryStatesChanged();
    partial void OnHasAuditEventsChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyAuditHistory));
    partial void OnIsBusyChanged(bool value) => NotifyEmptyHistoryStatesChanged();
    partial void OnIsHistoryLoadSuccessfulChanged(bool value) => NotifyEmptyHistoryStatesChanged();

    private void NotifyEmptyHistoryStatesChanged()
    {
        OnPropertyChanged(nameof(ShowEmptySessionList));
        OnPropertyChanged(nameof(ShowSessionFilterEmptyAction));
        OnPropertyChanged(nameof(ShowSessionFilterHeaderClearButton));
        OnPropertyChanged(nameof(ShowEmptySessionDetail));
        OnPropertyChanged(nameof(ShowActivityEmptyState));
        OnPropertyChanged(nameof(ShowActivitySummary));
        OnPropertyChanged(nameof(ActivityStatisticsAvailable));
        OnPropertyChanged(nameof(ShowEmptyExecutionHistory));
        OnPropertyChanged(nameof(ShowEmptyAuditHistory));
        OnPropertyChanged(nameof(ShowEmptyExecutionDayClearAction));
        OnPropertyChanged(nameof(ShowExecutionFilterClearButton));
    }

    public void RefreshLocalizedText()
    {
        RefreshAuditFilterOptions();
        // The localized labels are also the ComboBox values. Save their semantic
        // positions before updating the collections, since TwoWay SelectedItem
        // bindings can temporarily clear their source while items are replaced.
        var providerIndex = Math.Max(0, ProviderFilters.IndexOf(ProviderFilter));
        var sortIndex = Math.Max(0, SessionSortOptions.IndexOf(SessionSort));
        var previousWorkspace = WorkspaceFilter;
        var allWorkspaceSelected = WorkspaceFilters.Count > 0 &&
            string.Equals(previousWorkspace, WorkspaceFilters[0], StringComparison.Ordinal);

        _refreshingLocalizedFilters = true;
        try
        {
            ReplaceOptions(ProviderFilters,
                [DesktopText.Get("HistoryProviderAll"), "Slack", "Mattermost", "Discord", DesktopText.Get("Local")]);
            ReplaceOptions(SessionSortOptions,
                [DesktopText.Get("HistorySortRecent"), DesktopText.Get("HistorySortName"), DesktopText.Get("HistorySortUsage")]);
            var allWorkspace = DesktopText.Get("HistoryWorkspaceAll");
            if (WorkspaceFilters.Count == 0) WorkspaceFilters.Add(allWorkspace);
            else WorkspaceFilters[0] = allWorkspace;

            ProviderFilter = ProviderFilters[Math.Min(providerIndex, ProviderFilters.Count - 1)];
            SessionSort = SessionSortOptions[Math.Min(sortIndex, SessionSortOptions.Count - 1)];
            WorkspaceFilter = allWorkspaceSelected ? allWorkspace : previousWorkspace;
        }
        finally { _refreshingLocalizedFilters = false; }
        ApplySessionFilter();

        foreach (var name in new[]
        {
            nameof(ProviderFilters), nameof(SessionSortOptions), nameof(WorkspaceFilters),
            nameof(SearchLabel), nameof(SearchPlaceholder), nameof(ProviderLabel), nameof(FiltersLabel), nameof(CloseFiltersLabel),
            nameof(WorkspaceFilterLabel), nameof(SortLabel), nameof(ShowSelectedSessionLabel), nameof(ClearSessionFiltersLabel),
            nameof(RenameSessionLabel), nameof(HasSessionFilters), nameof(SelectedSessionTitle),
            nameof(NoSessionSelectedText), nameof(SessionListEmptyHeading), nameof(SessionListEmptyDescription),
            nameof(SessionDetailEmptyHeading), nameof(SessionDetailEmptyDescription),
            nameof(ChannelIdLabel), nameof(ThreadIdLabel), nameof(UserIdLabel),
            nameof(OriginLabel), nameof(WorkspacePathLabel), nameof(AgentLabel), nameof(SessionIdLabel),
            nameof(BackToConversationsLabel), nameof(ContinueInOriginalThreadHint), nameof(ConversationHeading),
            nameof(RuntimeHeading), nameof(PolicyHeading), nameof(IdentifiersHeading), nameof(IdentifiersSummary),
            nameof(ActionsHeading), nameof(EditModelLabel), nameof(SwitchAgentLabel), nameof(EditPolicyLabel),
            nameof(StartFreshLabel), nameof(OpenAgentSettingsLabel), nameof(RecordSearchPlaceholder), nameof(NoExecutionsText), nameof(NoAuditText),
            nameof(ExecutionEmptyHeading), nameof(ExecutionEmptyDescription), nameof(AuditEmptyDescription),
            nameof(ClearExecutionDayFilterLabel)
        })
            OnPropertyChanged(name);

        NotifySummariesChanged();
    }

    private static void ReplaceOptions(ObservableCollection<string> target, IReadOnlyList<string> values)
    {
        for (var index = 0; index < Math.Min(target.Count, values.Count); index++)
            if (!string.Equals(target[index], values[index], StringComparison.Ordinal))
                target[index] = values[index];
        while (target.Count > values.Count) target.RemoveAt(target.Count - 1);
        while (target.Count < values.Count) target.Add(values[target.Count]);
    }

    private bool _refreshingLocalizedFilters;
    private CancellationTokenSource? _searchDebounce;
    partial void OnSearchQueryChanged(string value)
    {
        _searchDebounce?.Cancel();
        _searchDebounce?.Dispose();
        _searchDebounce = null;
        // Keep the filter chip and clear command responsive; only the list rebuild waits.
        OnPropertyChanged(nameof(HasSessionFilters));
        ClearSessionFiltersCommand.NotifyCanExecuteChanged();
        if (string.IsNullOrWhiteSpace(value)) { ApplyChangedSessionCriteria(); return; }
        var debounce = _searchDebounce = new CancellationTokenSource();
        _ = ApplySessionFilterAfterDelayAsync(debounce.Token);
    }

    private async Task ApplySessionFilterAfterDelayAsync(CancellationToken cancellationToken)
    {
        try { await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken); }
        catch (OperationCanceledException) { return; }
        ApplySessionFilter();
        SessionListCriteriaChanged?.Invoke();
    }
    partial void OnIsNarrowChanged(bool value) => NotifySummariesChanged();
    partial void OnProviderFilterChanged(string value) => ApplyChangedSessionCriteria();
    partial void OnWorkspaceFilterChanged(string value) => ApplyChangedSessionCriteria();
    partial void OnSessionSortChanged(string value) => ApplyChangedSessionCriteria();

    /// <summary>
    /// Raised after the user changes the sort, search or filters, so the list can show its new first rows.
    /// Background reloads keep the current scroll position and do not raise it.
    /// </summary>
    public event Action? SessionListCriteriaChanged;

    private void ApplyChangedSessionCriteria()
    {
        if (_refreshingLocalizedFilters) return;
        ApplySessionFilter();
        SessionListCriteriaChanged?.Invoke();
    }
    partial void OnSelectedSessionChanged(SessionHistoryRow? value)
    {
        RefreshSessionExecutions();
        OnPropertyChanged(nameof(HasSelectedSession));
        OnPropertyChanged(nameof(SelectedSessionTitle));
        OnPropertyChanged(nameof(IdentifiersSummary));
        OnPropertyChanged(nameof(ShowEmptySessionDetail));
        RenameSelectedSessionCommand.NotifyCanExecuteChanged();
    }
    public bool HasSelectedSession => SelectedSession is not null;

    private void NotifySummariesChanged()
    {
        OnPropertyChanged(nameof(ConversationsTabTitle));
        OnPropertyChanged(nameof(ExecutionsTabTitle));
        OnPropertyChanged(nameof(AuditTabTitle));
        OnPropertyChanged(nameof(SessionResultSummary));
        OnPropertyChanged(nameof(SessionListEmptyText));
        OnPropertyChanged(nameof(SessionListEmptyHeading));
        OnPropertyChanged(nameof(SessionListEmptyDescription));
        OnPropertyChanged(nameof(ShowEmptySessionList));
        OnPropertyChanged(nameof(ShowSessionFilterEmptyAction));
        OnPropertyChanged(nameof(ShowSessionFilterHeaderClearButton));
    }

    private void ApplySessionFilter()
    {
        var selectedKey = SelectedSession?.Binding.Key;
        var query = SearchQuery.Trim();
        var provider = ProviderFilter;
        var allWorkspaces = DesktopText.Get("HistoryWorkspaceAll");
        var allProviders = DesktopText.Get("HistoryProviderAll");
        var sortByName = DesktopText.Get("HistorySortName");
        var sortByUsage = DesktopText.Get("HistorySortUsage");
        var workspace = WorkspaceFilter;
        var filtered = Sessions.Where(row =>
            (provider == allProviders || row.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase)) &&
            (workspace == allWorkspaces || PathsEqual(row.WorkspaceFullPath, workspace)) &&
            (query.Length == 0 || row.SearchIndex.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        var matches = SessionSort switch
        {
            var sort when sort == sortByName => filtered
                .OrderBy(static row => row.ListTitle, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static row => row.WorkspaceName, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(static row => row.Binding.UpdatedAt).ToArray(),
            var sort when sort == sortByUsage => filtered
                .OrderByDescending(static row => row.ExecutionCount)
                .ThenByDescending(static row => row.Binding.UpdatedAt).ToArray(),
            _ => filtered.OrderByDescending(static row => row.Binding.UpdatedAt).ToArray()
        };

        var selected = selectedKey is null ? null : matches.FirstOrDefault(row => row.Binding.Key == selectedKey);
        var reset = ShouldBatchSessionResults(matches);
        var selectionMoved = selected is not null && FilteredSessions.IndexOf(selected) != Array.IndexOf(matches, selected);
        if (reset) FilteredSessions.ReplaceAll(matches);
        else ReplaceItems(FilteredSessions, matches);
        HasFilteredSessions = matches.Length > 0;
        if ((reset || selectionMoved) && selected is not null && Equals(SelectedSession, selected))
            OnPropertyChanged(nameof(SelectedSession)); // A removed or replaced item loses its ListView selection.
        else
            SelectedSession = selected;
        OnPropertyChanged(nameof(HasSessionFilters));
        OnPropertyChanged(nameof(SessionResultSummary));
        OnPropertyChanged(nameof(SessionListEmptyText));
        OnPropertyChanged(nameof(SessionListEmptyHeading));
        OnPropertyChanged(nameof(SessionListEmptyDescription));
        OnPropertyChanged(nameof(ShowEmptySessionList));
        OnPropertyChanged(nameof(ShowSessionFilterEmptyAction));
        OnPropertyChanged(nameof(ShowSessionFilterHeaderClearButton));
        ClearSessionFiltersCommand.NotifyCanExecuteChanged();
    }

    private bool ShouldBatchSessionResults(IReadOnlyList<SessionHistoryRow> matches)
    {
        const int batchThreshold = 16; // Same cutoff as the chat inbox list.
        var changes = Math.Abs(FilteredSessions.Count - matches.Count);
        var common = Math.Min(FilteredSessions.Count, matches.Count);
        for (var index = 0; changes < batchThreshold && index < common; index++)
            if (FilteredSessions[index] != matches[index]) changes++;
        return changes >= batchThreshold;
    }

    /// <summary>Updates a collection in place, touching only items that differ so unchanged content raises no UI churn.</summary>
    private static void ReplaceItems<T>(ObservableCollection<T> target, IReadOnlyList<T> items)
    {
        var common = Math.Min(target.Count, items.Count);
        for (var index = 0; index < common; index++)
            if (!EqualityComparer<T>.Default.Equals(target[index], items[index]))
                target[index] = items[index];
        while (target.Count > items.Count) target.RemoveAt(target.Count - 1);
        for (var index = common; index < items.Count; index++) target.Add(items[index]);
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private void UpdateWorkspaceFilters(IReadOnlyList<SessionBinding> bindings)
    {
        var previous = WorkspaceFilter;
        var all = DesktopText.Get("HistoryWorkspaceAll");
        var paths = bindings.Select(item => Path.GetFullPath(item.WorkspaceRoot))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        var options = new string[paths.Length + 1];
        options[0] = all;
        paths.CopyTo(options, 1);
        ReplaceItems(WorkspaceFilters, options);
        WorkspaceFilter = paths.Any(path => PathsEqual(path, previous)) ? paths.First(path => PathsEqual(path, previous)) : all;
        // Rebuilding ItemsSource can clear ComboBox selection even when the chosen value is unchanged.
        OnPropertyChanged(nameof(WorkspaceFilter));
    }

    [RelayCommand(CanExecute = nameof(CanClearSessionFilters))]
    private void ClearSessionFilters()
    {
        SearchQuery = string.Empty;
        ProviderFilter = DesktopText.Get("HistoryProviderAll");
        WorkspaceFilter = DesktopText.Get("HistoryWorkspaceAll");
    }

    private bool CanClearSessionFilters() => HasSessionFilters && !IsBusy;

    private static readonly long RefreshStalenessMs = (long)TimeSpan.FromMinutes(2).TotalMilliseconds;
    private string? _loadedStamp;
    private long _loadedAtTick;

    /// <summary>Cheap fingerprint of the history, audit and session files plus today's date.</summary>
    private Task<string> ComputeDataStampAsync()
    {
        var directory = _settingsStore.DirectoryPath;
        return Task.Run(() =>
        {
            var parts = new List<string> { DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture) };
            foreach (var name in new[] { "history.json", "audit.json", "sessions.json" })
            {
                var info = new FileInfo(Path.Combine(directory, name));
                parts.Add(info.Exists ? $"{info.LastWriteTimeUtc.Ticks}:{info.Length}" : "-");
            }
            return string.Join("|", parts);
        });
    }

    /// <summary>
    /// Navigation entry point: reloads on first show, when the backing files changed, while a run
    /// was live (liveness is not visible in the files), or after a short staleness window.
    /// The refresh button and data maintenance still call <see cref="RefreshAsync"/> to force a reload.
    /// </summary>
    public async Task RefreshIfStaleAsync()
    {
        if (IsBusy) return;
        if (_loadedStamp is not null && IsHistoryLoadSuccessful &&
            Environment.TickCount64 - _loadedAtTick < RefreshStalenessMs &&
            !_activityRecords.Any(static record => record.Status == "running") &&
            string.Equals(await ComputeDataStampAsync(), _loadedStamp, StringComparison.Ordinal))
            return;
        await RefreshAsync();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public async Task RefreshAsync()
    {
        if (IsBusy) return;
        var indicatorStartedAt = System.Diagnostics.Stopwatch.StartNew();
        if (!_activityRecordsLoaded) IsInitialActivityLoading = true;
        IsHistoryLoadSuccessful = false;
        IsBusy = true;
        IsRefreshing = true;
        try
        {
            // Fingerprint before reading so a write during the load triggers another reload.
            var stamp = await ComputeDataStampAsync();
            await LoadHistoryContentsAsync();
            _loadedStamp = stamp;
            _loadedAtTick = Environment.TickCount64;
            // Counts are shown on the tab headers; the status line is kept for messages.
            Status = string.Empty;
        }
        catch (Exception ex)
        {
            if (!_activityRecordsLoaded) IsInitialActivityLoading = false;
            Status = DesktopText.Get("HistoryLoadFailed", ex.Message);
        }
        finally
        {
            var indicatorRemainder = TimeSpan.FromMilliseconds(300) - indicatorStartedAt.Elapsed;
            if (indicatorRemainder > TimeSpan.Zero) await Task.Delay(indicatorRemainder);
            IsRefreshing = false;
            IsBusy = false;
        }
        StartChatNameRefresh();
    }

    [RelayCommand(CanExecute = nameof(CanDetachSelectedSession))]
    private async Task DetachSelectedSessionAsync()
    {
        var selected = SelectedSession;
        if (selected is null || IsBusy) return;
        IsBusy = true;
        var auditFailed = false;
        string successMessage;
        try
        {
            if (ConfirmDetachAsync is null || !await ConfirmDetachAsync(selected)) return;
            Status = DesktopText.Get("HistoryDetaching");
            await _sessionStore.RemoveAsync(selected.Binding.Key);
            try
            {
                var key = selected.Binding.Key;
                await _auditStore.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, "detached", null,
                    key.Provider, key.ChannelId, key.ThreadId), CancellationToken.None);
            }
            catch { auditFailed = true; }

            successMessage = auditFailed
                ? DesktopText.Get("HistoryDetachedAuditFailed")
                : DesktopText.Get("HistoryDetached");
            try
            {
                await RefreshContentsAsync(successMessage);
            }
            catch
            {
                Status = DesktopText.Get("HistoryRefreshAfterDetachFailed", successMessage);
            }
        }
        catch (Exception ex)
        {
            Status = DesktopText.Get("HistoryDetachFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanRefresh() => !IsBusy;
    private bool CanDetachSelectedSession() => SelectedSession is not null && !IsBusy;
    private bool CanEditSelectedSessionModel() => SelectedSession is { Binding.NextAgentProvider: null } selected && !IsBusy &&
        ConversationAgentService.ProviderOf(selected.Binding) is AgentProfile.Codex or AgentProfile.Claude or AgentProfile.Gemini or AgentProfile.GitHubCopilot or AgentProfile.Antigravity or AgentProfile.Kiro or AgentProfile.Qwen or AgentProfile.Kimi or AgentProfile.Muse;

    private bool CanSwitchSelectedAgent() => SelectedSession is { } selected && !IsBusy &&
        selected.Binding.Key.UserId is not null && selected.Binding.Key.Origin is not null &&
        selected.Binding.Key.Provider is "slack" or "mattermost" or "discord" &&
        ConversationAgentService.ProviderOf(selected.Binding) is AgentProfile.Codex or AgentProfile.Claude or AgentProfile.Gemini or AgentProfile.GitHubCopilot or AgentProfile.Antigravity or AgentProfile.Kiro or AgentProfile.Qwen or AgentProfile.Kimi or AgentProfile.Muse;

    [RelayCommand(CanExecute = nameof(CanSwitchSelectedAgent))]
    private async Task SwitchSelectedAgentAsync()
    {
        if (SelectedSession is not { } selected || IsBusy || ChooseAgentSwitchAsync is null) return;
        IsBusy = true;
        try
        {
            var connections = new AgentConnectionStore();
            var summaries = new ConversationSummaryStore();
            var profiles = await connections.ListAsync();
            ConversationSummary? summary;
            try { summary = await summaries.FindAsync(selected.Binding.Key); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException or FormatException)
            {
                // Handoff notes are optional; a damaged/unreadable note must not block an explicit fresh switch.
                summary = null;
            }
            if (summary?.SessionId != selected.SessionId) summary = null;
            var selection = await ChooseAgentSwitchAsync(selected, profiles, summary);
            if (selection is null) return;
            await new ConversationAgentService(_sessionStore, connections, summaries).SwitchAsync(selected.Binding,
                await _settingsStore.LoadAsync(), selection, _ => Task.FromResult(true));
            await _auditStore.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, "agent_changed", null,
                selected.Binding.Key.Provider, selected.ChannelId, selected.ThreadId));
            await RefreshContentsAsync(DesktopText.Get("AgentSwitchSaved", selection.Provider));
            SelectedSession = Sessions.FirstOrDefault(row => row.Binding.Key == selected.Binding.Key);
        }
        catch { Status = DesktopText.Get("AgentSwitchFailed"); }
        finally { IsBusy = false; }
    }
    private bool CanEditSelectedSessionPolicy() => SelectedSession is { Binding.NextAgentProvider: null } && !IsBusy;
    private bool CanRenameSelectedSession() => SelectedSession is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanEditSelectedSessionPolicy))]
    private async Task EditSelectedSessionPolicyAsync()
    {
        var selected = SelectedSession;
        if (selected is null || IsBusy || EditSessionPolicyAsync is null) return;
        IsBusy = true;
        try
        {
            var settings = await _settingsStore.LoadAsync();
            settings = await _sessionStore.ApplyWorkspaceAsync(selected.Binding.Key, settings);
            var selection = await EditSessionPolicyAsync(selected, settings);
            if (selection is null) return;
            await _sessionStore.UpdateExecutionPolicyAsync(selected.Binding.Key, selection.ChatApprovalMode,
                selection.ChatResultMode, selection.AgentPermissionMode, CancellationToken.None);
            await RefreshContentsAsync(DesktopText.Get("HistoryPolicySaved"));
            SelectedSession = Sessions.FirstOrDefault(row => row.Binding.Key == selected.Binding.Key);
        }
        catch (Exception ex)
        {
            Status = DesktopText.Get("HistoryPolicySaveFailed", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanEditSelectedSessionModel))]
    private async Task EditSelectedSessionModelAsync()
    {
        var selected = SelectedSession;
        if (selected is null || IsBusy || EditSessionModelAsync is null) return;
        IsBusy = true;
        try
        {
            var settings = await _settingsStore.LoadAsync();
            settings = await _sessionStore.ApplyWorkspaceAsync(selected.Binding.Key, settings);
            var selection = await EditSessionModelAsync(selected, settings);
            if (selection is null) return;
            await _sessionStore.UpdateModelAndEffortAsync(selected.Binding,
                string.IsNullOrWhiteSpace(selection.Model) ? null : selection.Model.Trim(),
                selection.ReasoningEffort, CancellationToken.None);
            await RefreshContentsAsync(DesktopText.Get("HistoryModelSaved"));
            SelectedSession = Sessions.FirstOrDefault(row => row.Binding.Key == selected.Binding.Key);
        }
        catch
        {
            Status = DesktopText.Get("HistoryModelSaveFailed");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRenameSelectedSession))]
    private async Task RenameSelectedSessionAsync()
    {
        var selected = SelectedSession;
        if (selected is null || IsBusy || RenameSessionAsync is null) return;
        IsBusy = true;
        try
        {
            var displayName = await RenameSessionAsync(selected);
            if (displayName is null) return;
            await _sessionStore.UpdateDisplayNameAsync(selected.Binding.Key, displayName, CancellationToken.None);
            // An explicit rename can invalidate a search on the previous alias. Clear text search
            // only when the renamed row no longer matches, leaving provider/workspace scopes intact.
            if (!string.IsNullOrWhiteSpace(SearchQuery))
            {
                var renamed = selected with { Binding = selected.Binding with { DisplayName = displayName.Trim() } };
                if (!renamed.SearchIndex.Contains(SearchQuery.Trim(), StringComparison.OrdinalIgnoreCase))
                    SearchQuery = string.Empty;
            }
            await RefreshContentsAsync(DesktopText.Get("HistoryRenameSaved"));
            SelectedSession = FilteredSessions.FirstOrDefault(row => row.Binding.Key == selected.Binding.Key);
        }
        catch (Exception ex)
        {
            Status = DesktopText.Get("HistoryRenameFailed", ex.Message);
        }
        finally { IsBusy = false; }
    }

    private async Task RefreshContentsAsync(string successMessage)
    {
        IsHistoryLoadSuccessful = false;
        await LoadHistoryContentsAsync();
        Status = successMessage;
        StartChatNameRefresh();
    }

    private async Task LoadHistoryContentsAsync()
    {
        var executionsTask = Task.Run(() => _executionStore.ListAsync());
        var sessionsTask = Task.Run(() => _sessionStore.ListAsync());
        var auditTask = Task.Run(async () => (await _auditStore.ListAsync())
            .OrderByDescending(static item => item.Timestamp).ToArray());
        await Task.WhenAll(executionsTask, sessionsTask, auditTask);
        var executions = await executionsTask;
        var sessions = await sessionsTask;
        var auditEvents = await auditTask;
        await LoadCachedChatNamesAsync(sessions);
        var chatNames = _chatNames;
        var sessionRows = await Task.Run(() => BuildSessionRows(sessions, executions, chatNames));
        var selectedKey = SelectedSession?.Binding.Key;
        SetExecutionRecords(executions);
        ReplaceItems(Sessions, sessionRows);
        UpdateWorkspaceFilters(sessions);
        ReplaceItems(AuditEvents, auditEvents.Select(audit => new AuditHistoryRow(audit, AuditColumns,
            AuditChatLabel(audit), AccessUserName(audit))).ToArray());
        HasExecutions = Executions.Count > 0;
        HasSessions = Sessions.Count > 0;
        HasAuditEvents = AuditEvents.Count > 0;
        RefreshAuditFilterOptions();
        SelectedSession = selectedKey is null ? null : Sessions.FirstOrDefault(row => row.Binding.Key == selectedKey);
        ApplySessionFilter();
        NotifySummariesChanged();
        IsHistoryLoadSuccessful = true;
    }

    private static IReadOnlyList<SessionHistoryRow> BuildSessionRows(
        IReadOnlyList<SessionBinding> bindings, IReadOnlyList<ExecutionRecord> records,
        IReadOnlyDictionary<SessionKey, ChatIdentityLabels> chatNames)
    {
        var ambiguous = new Dictionary<SessionExecutionIdentity, HashSet<string>>();
        foreach (var binding in bindings)
        {
            if (!TryGetIdentity(binding, out var identity) || binding.Key.Origin is not { } origin) continue;
            if (!ambiguous.TryGetValue(identity, out var origins)) ambiguous[identity] = origins = new HashSet<string>(StringComparer.Ordinal);
            origins.Add(origin);
        }
        var ambiguousIdentities = ambiguous.Where(static item => item.Value.Count > 1)
            .Select(static item => item.Key).ToHashSet();

        var executions = new Dictionary<SessionExecutionIdentity, ExecutionActivityAccumulator>();
        var seenIds = new HashSet<Guid>();
        foreach (var record in records)
        {
            if (!seenIds.Add(record.Id) || !TryGetIdentity(record, out var identity)) continue;
            if (!executions.TryGetValue(identity, out var activity)) executions[identity] = activity = new ExecutionActivityAccumulator();
            activity.Add(record);
        }

        return bindings.Select(binding =>
        {
            if (!TryGetIdentity(binding, out var identity) || ambiguousIdentities.Contains(identity) || !executions.TryGetValue(identity, out var activity))
                return new SessionHistoryRow(binding, ChatLabels: chatNames.GetValueOrDefault(binding.Key));
            return new SessionHistoryRow(binding, activity.Count, activity.LatestStatus, activity.LatestModel,
                chatNames.GetValueOrDefault(binding.Key));
        }).OrderByDescending(static row => row.Binding.UpdatedAt).ToArray();
    }

    private static bool TryGetIdentity(SessionBinding binding, out SessionExecutionIdentity identity)
    {
        if (binding.Key.UserId is { Length: > 0 } userId && binding.Key.Origin is { Length: > 0 } &&
            !string.IsNullOrWhiteSpace(binding.SessionId))
        {
            identity = new SessionExecutionIdentity(binding.Key.Provider.ToLowerInvariant(), binding.Key.ChannelId,
                binding.Key.ThreadId, userId, binding.SessionId);
            return true;
        }
        identity = default;
        return false;
    }

    private static bool TryGetIdentity(ExecutionRecord record, out SessionExecutionIdentity identity)
    {
        if (!string.IsNullOrWhiteSpace(record.UserId) && !string.IsNullOrWhiteSpace(record.SessionId))
        {
            identity = new SessionExecutionIdentity(record.Source.ToLowerInvariant(), record.ChannelId,
                record.ThreadId, record.UserId, record.SessionId);
            return true;
        }
        identity = default;
        return false;
    }

    private readonly record struct SessionExecutionIdentity(
        string Provider, string ChannelId, string ThreadId, string UserId, string SessionId);

    private sealed class ExecutionActivityAccumulator
    {
        public int Count { get; private set; }
        public DateTimeOffset LatestStartedAt { get; private set; }
        public string? LatestStatus { get; private set; }
        public string? LatestModel { get; private set; }

        public void Add(ExecutionRecord record)
        {
            Count++;
            if (Count > 1 && record.StartedAt <= LatestStartedAt) return;
            LatestStartedAt = record.StartedAt;
            LatestStatus = record.Status;
            LatestModel = string.IsNullOrWhiteSpace(record.Usage?.Model) ? record.AgentModel : record.Usage.Model;
        }
    }
}

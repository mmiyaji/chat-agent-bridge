using ChatAgentBridge.Core;
using ChatAgentBridge.Core.History;
using ChatAgentBridge.Core.AppServer;
using ChatAgentBridge_Desktop.AgentSettings;
using ChatAgentBridge_Desktop.ModelSelection;
using ChatAgentBridge_Desktop.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatAgentBridge_Desktop.ViewModels;

public partial class MainPageViewModel : ObservableObject
{
    private readonly SettingsStore _settingsStore = new();
    private readonly AgentRunner _agentRunner = new();
    private readonly CodexAppServerRunner _appServerRunner = new();
    private readonly ExecutionHistoryStore _executionHistoryStore = new();
    private readonly AuditStore _auditStore = new();
    private CancellationTokenSource? _runCancellation;
    private BridgeSettings? _settings;
    private bool _closing;
    private bool _initializingSettings;
    private bool _applyingCatalogSelection;
    private string? _effortModel;
    private bool _hasCatalogForCurrentModel;
    private bool _unsupportedSavedEffort;
    private bool _chatConnectionConfirmed;
    private bool _chatConnectionPreparing;
    private bool _chatConnectionFailed;
    private bool _savedWorkspaceExists;
    private bool _hasSavedSettings;
    private bool _lastSaveSucceeded;
    private bool _adjustingAgentPermissionMode;
    private bool _agentPermissionModeAdjusted;
    private readonly bool _isAgentProfileEditor;
    private Startup.StartupState? _startupState;
    private readonly Startup.StartupOperationGuard _startupOperations = new();

    public ModelCatalogViewModel ModelCatalog { get; }
    public ExecutionUi.LiveOutputViewModel LiveOutput { get; } = new();
    public ObservableCollection<ReasoningEffortChoice> ReasoningEffortCandidates { get; } = [];

    public MainPageViewModel(bool isAgentProfileEditor = false)
    {
        _isAgentProfileEditor = isAgentProfileEditor;
        ReasoningEffortCandidates.Add(ReasoningEffortChoice.Default);
        ModelCatalog = new ModelCatalogViewModel(CreateSettingsSnapshot, ApplyCatalogModelSelection, SaveFetchedModelsAsync);
        SaveSettingsCommand.PropertyChanged += (_, _) =>
        {
            SaveGeneralSettingsCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanSavePendingSettings));
        };
        ModelCatalog.PropertyChanged += (_, e) =>
        {
            if ((e.PropertyName == nameof(ModelCatalog.Status) || e.PropertyName == nameof(ModelCatalog.IsLoading)) && !ModelCatalog.IsLoading)
                PopulateGlobalEfforts();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PersistedSettings)) RefreshLocalClaudeResume();
            if (e.PropertyName is nameof(IsRunning) or nameof(IsLoading) or nameof(IsSettingsLoaded) or
                nameof(HasUnsavedSettings) or nameof(IsSensitiveConfirmationPending) or nameof(HasManualWorkspaceError))
                OnPropertyChanged(nameof(CanSelectLocalClaudeResume));
            if (IsSettingsDraftProperty(e.PropertyName)) RefreshSettingsDraftChanges(notifyEdited: true);
            if (e.PropertyName == nameof(IsLoading) && !IsLoading) RefreshSettingsDraftChanges();
            if (e.PropertyName is nameof(HasUnsavedSettings) or nameof(IsSensitiveConfirmationPending))
                RunCommand.NotifyCanExecuteChanged();
            if (e.PropertyName is nameof(HasUnsavedSettings) or nameof(IsSettingsLoaded) or nameof(IsLoading) or nameof(IsRunning) or nameof(IsCheckingCli))
                OnPropertyChanged(nameof(HasManualTrustRecovery));
            if (e.PropertyName is nameof(IsSettingsLoaded) or nameof(IsLoading) or nameof(IsRunning) or nameof(AgentReasoningEffort) or nameof(SelectedReasoningEffort))
                OnPropertyChanged(nameof(CanSavePendingSettings));
            WizardSettingChanged(e.PropertyName);
            if (e.PropertyName is nameof(CliCheckSucceeded) or nameof(CliCheckFailed) or nameof(IsCheckingCli) or nameof(CliVersion) or nameof(IsCliCheckRestored))
                RefreshOverviewStatus();
            if (e.PropertyName is nameof(IsLoading) or nameof(IsCheckingCli) or nameof(CliCheckSucceeded) or nameof(CliCheckFailed) or
                nameof(CliVersion) or nameof(AgentProvider) or nameof(AgentExecutable) or nameof(AgentArguments) or nameof(AgentModel) or
                nameof(AgentReasoningEffort) or nameof(AgentPermissionMode) or nameof(AllowAgentNetwork) or nameof(UseAppServer) or nameof(HasUnsavedSettings))
                OnPropertyChanged(nameof(HasVerifiedAgentEditor));
            if (e.PropertyName is nameof(IsSettingsLoaded) or nameof(IsLoading) or nameof(IsRunning))
            {
                StartOnboardingCommand.NotifyCanExecuteChanged();
                PreviousOnboardingCommand.NotifyCanExecuteChanged();
                NextOnboardingCommand.NotifyCanExecuteChanged();
                DeferOnboardingCommand.NotifyCanExecuteChanged();
                CheckCliCommand.NotifyCanExecuteChanged();
                SaveGeneralSettingsCommand.NotifyCanExecuteChanged();
            }
            if (e.PropertyName is nameof(IsSettingsLoaded) or nameof(IsLoading) or nameof(IsRunning) or nameof(IsCheckingCli) or nameof(CliCheckSucceeded) or nameof(CliCheckFailed) or nameof(CliVersion) or nameof(AgentProvider) or nameof(AgentExecutable) or nameof(AgentArguments) or nameof(AgentModel) or nameof(AgentReasoningEffort) or nameof(UseAppServer) or nameof(AgentPermissionMode) or nameof(AllowAgentNetwork) or nameof(WorkspaceRoot) or nameof(TrustedWorkspaceRoots))
                RefreshConnectionCommands();
            if (e.PropertyName is nameof(IsSettingsLoaded) or nameof(IsLoading))
            {
                RefreshMattermostUsernameLookupCommands();
                RefreshMattermostThreadLookupCommands();
                RefreshSlackLookupCommands();
            }
            if (e.PropertyName is nameof(IsLoading) or nameof(IsSettingsLoaded) or nameof(WorkspaceRoot) or
                nameof(AgentExecutable) or nameof(AgentArguments) or nameof(AgentProvider) or nameof(AgentModel) or
                nameof(AgentReasoningEffort) or nameof(UseAppServer) or nameof(AutoConnectProvider) or nameof(RequireApproval) or
                nameof(MattermostServerUrl) or nameof(MattermostBypassProxy) or nameof(MattermostChannelId) or nameof(MattermostAllowDirectMessages) or nameof(MattermostToken) or nameof(MattermostAllowedUserIds) or
                nameof(SlackBotToken) or nameof(SlackAppToken) or nameof(SlackAllowDirectMessages) or nameof(SlackAllowedUserIds) or nameof(DiscordBotToken) or nameof(DiscordAllowedUserIds) or nameof(DiscordAllowedGuildIds) or nameof(DiscordAllowedChannelIds) or nameof(DiscordAllowedThreadIds) or nameof(DiscordAllowDirectMessages) or nameof(ShareApprovalsInChat) or nameof(ShareAgentQuestionsInChat) or nameof(PostConnectionNotice) or
                nameof(AgentPermissionMode) or nameof(AllowAgentNetwork) or nameof(TrustedWorkspaceRoots) or nameof(ChatApprovalMode) or
                nameof(AutoApproveSwitchCommands) or nameof(ChatResultMode) or nameof(ChatFollowUpMode) or nameof(ChatProgressDetail) or nameof(FileAttachmentApprovalMode) or nameof(FileAttachmentScope) or nameof(FileAttachmentMaxSizeMb) or nameof(FileAttachmentMaxCount) or nameof(FileAttachmentMaxTotalSizeMb) or
                nameof(SlackAllowedChannelIds) or nameof(SlackAllowedThreadIds) or nameof(MattermostAllowedThreadIds))
                RefreshSetupStepper();
            if (e.PropertyName is nameof(AgentPermissionMode) or nameof(AllowAgentNetwork) or nameof(TrustedWorkspaceRoots) or
                nameof(ChatApprovalMode) or nameof(ChatResultMode) or nameof(SlackAllowedChannelIds) or nameof(SlackAllowedThreadIds) or nameof(MattermostAllowedThreadIds) or nameof(AgentProvider) or nameof(UseAppServer))
            {
                OnPropertyChanged(nameof(ExecutionPolicySummary));
                OnPropertyChanged(nameof(CanConfigureAgentNetwork));
                OnPropertyChanged(nameof(CanConfigureAgentPermission));
                OnPropertyChanged(nameof(AgentPermissionStatus));
            }
        };
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReloadSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelRunCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadSettingsCommand))]
    [NotifyPropertyChangedFor(nameof(CanFetchModelCandidates))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelRunCommand))]
    public partial bool IsCancellationPending { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyPropertyChangedFor(nameof(CanFetchModelCandidates))]
    public partial bool IsSettingsLoaded { get; set; }

    [ObservableProperty] public partial string StatusTitle { get; set; } = ViewModelText.Get("LoadingSettings");
    [ObservableProperty] public partial string StatusMessage { get; set; } = ViewModelText.Get("CheckingSavedSettings");
    [ObservableProperty] public partial string StatusSeverity { get; set; } = "Informational";
    [ObservableProperty] public partial bool IsStatusOpen { get; set; } = true;
    [ObservableProperty] public partial string WorkspaceRoot { get; set; } = string.Empty;
    partial void OnWorkspaceRootChanged(string value) => InvalidateModelCatalog();
    [ObservableProperty] public partial string AgentExecutable { get; set; } = "codex";
    partial void OnAgentExecutableChanged(string value) => InvalidateModelCatalog();
    [ObservableProperty] public partial string AgentArguments { get; set; } = "exec --json -";
    partial void OnAgentArgumentsChanged(string value) => InvalidateModelCatalog();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCodexProvider)), NotifyPropertyChangedFor(nameof(IsPreviewProvider)), NotifyPropertyChangedFor(nameof(IsLegacyProvider)), NotifyPropertyChangedFor(nameof(IsCustomProvider)), NotifyPropertyChangedFor(nameof(IsBasicProvider)), NotifyPropertyChangedFor(nameof(IsArgumentsEditable)), NotifyPropertyChangedFor(nameof(BasicProviderHelp)), NotifyPropertyChangedFor(nameof(AgentProviderDisplayName)), NotifyPropertyChangedFor(nameof(SupportsModel)), NotifyPropertyChangedFor(nameof(SupportsReasoning)), NotifyPropertyChangedFor(nameof(SupportsModelCatalog)), NotifyPropertyChangedFor(nameof(IsAntigravityProvider)), NotifyPropertyChangedFor(nameof(CanSelectReadOnlyPermission)), NotifyPropertyChangedFor(nameof(CanSelectWorkspaceWritePermission)), NotifyPropertyChangedFor(nameof(CanFetchModelCandidates)), NotifyPropertyChangedFor(nameof(CanShareApprovalsInChat)), NotifyPropertyChangedFor(nameof(CanConfigureAgentPermission)), NotifyPropertyChangedFor(nameof(AgentPermissionStatus))]
    public partial string AgentProvider { get; set; } = "codex";
    public bool IsLegacyProvider => AgentProvider == "gemini";
    public bool IsPreviewProvider => AgentProvider is "qwen" or "kimi" or "muse";
    public bool IsCodexProvider => AgentProvider == "codex";
    public bool IsCustomProvider => AgentProvider == "custom";
    public bool IsAntigravityProvider => AgentProvider == "antigravity";
    public bool IsBasicProvider => AgentEditorCapabilities.IsBasic(AgentProvider);
    public bool IsArgumentsEditable => AgentEditorCapabilities.IsArgumentsEditable(AgentProvider);
    public bool SupportsModel => AgentEditorCapabilities.SupportsModel(AgentProvider);
    public bool SupportsReasoning => AgentEditorCapabilities.SupportsReasoning(AgentProvider);
    public bool SupportsModelCatalog => AgentEditorCapabilities.SupportsModelCatalog(AgentProvider);
    public string AgentProviderDisplayName => AgentProvider switch
    {
        "codex" => "Codex", "claude" => "Claude Code", "gemini" => "Gemini CLI",
        "github-copilot" => "GitHub Copilot CLI", "antigravity" => "Antigravity CLI", "kiro" => "Kiro CLI", "qwen" => "Qwen Code", "kimi" => "Kimi Code CLI", "muse" => "Muse Code CLI", _ => ViewModelText.Get("CustomCliName")
    };
    public string BasicProviderHelp => ViewModelText.Get(IsCustomProvider ? "BasicProviderHelp" : IsAntigravityProvider ? "AntigravityProviderHelp" : AgentProvider == "kiro" ? "KiroProviderHelp" : AgentProvider == "qwen" ? "QwenProviderHelp" : AgentProvider == "kimi" ? "KimiProviderHelp" : AgentProvider == "muse" ? "MuseProviderHelp" : "SessionCliProviderHelp");
    public bool CanFetchModelCandidates => SupportsModelCatalog && IsSettingsLoaded && !IsRunning && !_closing;
    [ObservableProperty] public partial string AgentModel { get; set; } = "";
    partial void OnAgentModelChanged(string value)
    {
        if (_restoringSettingsDraft) return;
        if (!_initializingSettings && !_applyingCatalogSelection && IsSettingsLoaded &&
            !string.Equals(_effortModel, NormalizeModel(value), StringComparison.Ordinal))
        {
            AgentReasoningEffort = null;
            _unsupportedSavedEffort = false;
            _effortModel = NormalizeModel(value);
        }
        if (!_applyingCatalogSelection) PopulateGlobalEfforts();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial ReasoningEffortChoice? SelectedReasoningEffort { get; set; }
    partial void OnSelectedReasoningEffortChanged(ReasoningEffortChoice? value)
    {
        if (value is null) return;
        AgentReasoningEffort = value.Id;
        _unsupportedSavedEffort = false;
        ModelEffortStatus = "";
        SaveSettingsCommand.NotifyCanExecuteChanged();
        RunCommand.NotifyCanExecuteChanged();
    }
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial string? AgentReasoningEffort { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasModelEffortStatus))]
    public partial string ModelEffortStatus { get; set; } = "";
    public bool HasModelEffortStatus => !string.IsNullOrWhiteSpace(ModelEffortStatus);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(WizardAutoConnect))] public partial string AutoConnectProvider { get; set; } = "none";
    [ObservableProperty] public partial bool StartWithWindows { get; set; }
    [ObservableProperty] public partial bool CanChangeStartup { get; set; }
    [ObservableProperty] public partial string StartupStatus { get; set; } = ViewModelText.Get("CheckingStartupSettings");
    private readonly Startup.StartupTaskService _startup = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsExecMode)), NotifyPropertyChangedFor(nameof(CanShareApprovalsInChat)), NotifyPropertyChangedFor(nameof(CanConfigureAgentPermission)), NotifyPropertyChangedFor(nameof(AgentPermissionStatus))]
    public partial bool UseAppServer { get; set; }
    partial void OnUseAppServerChanged(bool value)
    {
        InvalidateModelCatalog();
        if (!value && !_restoringSettingsDraft && !_initializingSettings && !IsLoading && AgentPermissionMode == "ask")
            SetAgentPermissionModeAfterCapabilityLoss();
    }
    public bool IsExecMode => !UseAppServer;
    public bool CanShareApprovalsInChat => IsCodexProvider && UseAppServer;
    [ObservableProperty] public partial string MattermostServerUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial bool MattermostBypassProxy { get; set; }
    [ObservableProperty] public partial string MattermostChannelId { get; set; } = string.Empty;
    [ObservableProperty] public partial bool MattermostAllowDirectMessages { get; set; }
    [ObservableProperty] public partial string SlackBotToken { get; set; } = string.Empty;
    [ObservableProperty] public partial string SlackAppToken { get; set; } = string.Empty;
    [ObservableProperty] public partial bool SlackAllowDirectMessages { get; set; }
    [ObservableProperty] public partial string DiscordBotToken { get; set; } = string.Empty;
    [ObservableProperty] public partial string MattermostAllowedUserIds { get; set; } = string.Empty;
    [ObservableProperty] public partial string SlackAllowedUserIds { get; set; } = string.Empty;
    [ObservableProperty] public partial string DiscordAllowedUserIds { get; set; } = string.Empty;
    [ObservableProperty] public partial string DiscordAllowedGuildIds { get; set; } = string.Empty;
    [ObservableProperty] public partial string DiscordAllowedChannelIds { get; set; } = string.Empty;
    [ObservableProperty] public partial string DiscordAllowedThreadIds { get; set; } = string.Empty;
    [ObservableProperty] public partial bool DiscordAllowDirectMessages { get; set; }
    [ObservableProperty] public partial bool ShareApprovalsInChat { get; set; }
    [ObservableProperty] public partial bool ShareAgentQuestionsInChat { get; set; }
    [ObservableProperty] public partial bool PostConnectionNotice { get; set; }
    [ObservableProperty] public partial bool RequireApproval { get; set; } = true;
    [ObservableProperty] public partial string AgentPermissionMode { get; set; } = "inherit";
    partial void OnAgentPermissionModeChanged(string value)
    {
        if (!_adjustingAgentPermissionMode) _agentPermissionModeAdjusted = false;
        OnPropertyChanged(nameof(CanConfigureAgentNetwork));
        OnPropertyChanged(nameof(AgentPermissionStatus));
        OnPropertyChanged(nameof(ExecutionPolicySummary));
    }
    [ObservableProperty] public partial bool AllowAgentNetwork { get; set; }
    [ObservableProperty] public partial string TrustedWorkspaceRoots { get; set; } = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAutoApproveSwitchCommands))]
    public partial string ChatApprovalMode { get; set; } = "auto";
    [ObservableProperty] public partial bool AutoApproveSwitchCommands { get; set; }
    // First-only approval also permits switches after this conversation has been approved.
    public bool CanAutoApproveSwitchCommands => ChatApprovalMode is "auto" or "first";
    partial void OnChatApprovalModeChanged(string value)
    {
        if (value is not ("auto" or "first")) AutoApproveSwitchCommands = false;
    }
    [ObservableProperty] public partial string ChatResultMode { get; set; } = "auto";
    [ObservableProperty] public partial string ChatFollowUpMode { get; set; } = ChatFollowUpPolicy.Queue;
    [ObservableProperty] public partial string ChatProgressDetail { get; set; } = ChatAgentBridge.Core.ChatProgressDetail.Standard;
    [ObservableProperty] public partial string FileAttachmentApprovalMode { get; set; } = "always";
    [ObservableProperty] public partial string FileAttachmentScope { get; set; } = "run";
    [ObservableProperty] public partial double FileAttachmentMaxSizeMb { get; set; } = 10;
    [ObservableProperty] public partial double FileAttachmentMaxCount { get; set; } = 3;
    [ObservableProperty] public partial double FileAttachmentMaxTotalSizeMb { get; set; } = 20;
    [ObservableProperty] public partial string SlackAllowedChannelIds { get; set; } = string.Empty;
    [ObservableProperty] public partial string SlackAllowedThreadIds { get; set; } = string.Empty;
    [ObservableProperty] public partial string MattermostAllowedThreadIds { get; set; } = string.Empty;
    public bool CanConfigureAgentNetwork => IsCodexProvider && AgentPermissionMode is "workspace-write" or "ask";
    public bool CanConfigureAgentPermission => AgentEditorCapabilities.CanConfigurePermission(AgentProvider);
    public bool CanSelectReadOnlyPermission => !IsAntigravityProvider && AgentProvider != "kimi";
    public bool CanSelectWorkspaceWritePermission => AgentProvider != "kimi";
    public string AgentPermissionStatus => AgentProvider == "kimi" ? ViewModelText.Get("KimiPermissionHelp") : IsAntigravityProvider ? ViewModelText.Get("AntigravityPermissionHelp")
        : IsBasicProvider ? ViewModelText.Get("BasicPermissionManagedByCli")
        : _agentPermissionModeAdjusted ? ViewModelText.Get("AskPermissionChangedToReadOnly")
        // The CLI default can block or pause work that the chat user cannot unblock from outside; say so instead of changing it.
        : AgentPermissionMode == "inherit" && IsCodexProvider ? ViewModelText.Get(UseAppServer ? "InheritLimitCodexAppServer" : "InheritLimitCodexExec")
        : AgentPermissionMode == "inherit" && AgentProvider == AgentProfile.Claude ? ViewModelText.Get("InheritLimitClaude")
        : string.Empty;
    private string NetworkPolicyLabel => !IsCodexProvider ? ViewModelText.Get("NetworkManagedByCli")
        : AgentPermissionMode == "full-access" ? ViewModelText.Get("NetworkUnrestrictedFullAccess")
        : AgentPermissionMode == "inherit" && !UseAppServer ? ViewModelText.Get("UseCliNetworkSettings")
        : AgentPermissionMode is "inherit" or "read-only" ? ViewModelText.Get("NotAllowed")
        : AllowAgentNetwork ? ViewModelText.Get("Allowed") : ViewModelText.Get("NotAllowed");
    public string ExecutionPolicySummary => ViewModelText.Get("ExecutionPolicySummary",
        !string.IsNullOrWhiteSpace(SlackAllowedChannelIds) || !string.IsNullOrWhiteSpace(SlackAllowedThreadIds) || !string.IsNullOrWhiteSpace(MattermostAllowedThreadIds) ? ViewModelText.Get("SpecifiedConversationsOnly") : ViewModelText.Get("AllowedUsersOnly"),
        ChatApprovalLabel(ChatApprovalMode),
        string.IsNullOrWhiteSpace(TrustedWorkspaceRoots) ? ViewModelText.Get("CurrentWorkspaceOnly") : ViewModelText.Get("TrustedWorkspacesOnly"),
        PermissionLabel(AgentPermissionMode), NetworkPolicyLabel, ResultLabel(ChatResultMode));
    [ObservableProperty] public partial string Prompt { get; set; } = string.Empty;
    [ObservableProperty] public partial string Output { get; set; } = ViewModelText.Get("ExecutionOutputPlaceholder");
    [ObservableProperty] public partial string UsageSummary { get; set; } = ViewModelText.Get("UsagePlaceholder");
    [ObservableProperty] public partial string SettingsLocation { get; set; } = string.Empty;
    [ObservableProperty] public partial string SavedAgentSummary { get; set; } = ViewModelText.Get("NotLoaded");
    [ObservableProperty] public partial double SetupProgressValue { get; set; }
    [ObservableProperty] public partial string SetupStepOneStatus { get; set; } = ViewModelText.Get("LoadingSettingsPeriod");
    [ObservableProperty] public partial string SetupStepTwoStatus { get; set; } = ViewModelText.Get("LoadingSettingsPeriod");
    [ObservableProperty] public partial string SetupStepThreeStatus { get; set; } = ViewModelText.Get("CheckingConnectionState");
    [ObservableProperty] public partial string SetupCompletionSummary { get; set; } = ViewModelText.Get("CheckingSettings");
    [ObservableProperty] public partial string SetupNextAction { get; set; } = ViewModelText.Get("CheckingSavedSettings");
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSetupDraftNotice))]
    public partial string SetupDraftNotice { get; set; } = "";
    public bool HasSetupDraftNotice => !string.IsNullOrEmpty(SetupDraftNotice);

    public void SetChatConnectionState(bool connected, bool connecting, bool failed = false, string? target = null, string? provider = null)
    {
        _overviewConnectedTarget = target ?? "";
        _overviewConnectedProvider = connected || connecting ? provider ?? "" : "";
        _chatConnectionConfirmed = connected;
        if (!connected) ClearWizardConnection();
        _chatConnectionPreparing = connecting;
        _chatConnectionFailed = failed;
        RefreshSetupStepper();
    }

    public Func<BridgeSettings, string, Task<bool>>? ConfirmExecutionAsync { get; set; }
    public Func<AppServerApproval, CancellationToken, Task<AppServerDecision>>? ServerApprovalHandler { get; set; }
    public Func<AppServerInput, CancellationToken, Task<IReadOnlyDictionary<string, string[]>?>>? ServerInputHandler { get; set; }
    public string MattermostToken { get; private set; } = string.Empty;
    public bool IsAgentProfileEditor => _isAgentProfileEditor;
    public BridgeSettings? PersistedSettings => _settings;
    public event Action? SettingsSaved;

    public async Task LoadAsync()
    {
        if (_isAgentProfileEditor)
        {
            if (_agentEditorSharedSettings is null || _agentEditorProvider is null)
            {
                IsSettingsLoaded = false;
                StatusTitle = ViewModelText.Get("SettingsLoadFailed");
                StatusMessage = ViewModelText.Get("SettingsLoadFailedDetails", "An agent profile must be selected first.");
                StatusSeverity = "Error";
                IsStatusOpen = true;
                IsLoading = false;
                return;
            }
            await LoadAgentEditorCoreAsync(_agentEditorSharedSettings, _agentEditorProvider);
            return;
        }
        SettingsLocation = _settingsStore.DirectoryPath;
        _restoringSettingsDraft = true;
        IsLoading = true;
        IsSettingsLoaded = false;
        StatusTitle = ViewModelText.Get("LoadingSettings");
        StatusMessage = ViewModelText.Get("CheckingSavedSettings");
        StatusSeverity = "Informational";
        IsStatusOpen = true;
        try
        {
            var settingsStore = _settingsStore;
            _settings = await Task.Run(() => settingsStore.LoadAsync());
            OnPropertyChanged(nameof(PersistedSettings));
            // Probing a missing or network workspace path can block; keep it off the UI thread.
            var settingsFilePath = Path.Combine(_settingsStore.DirectoryPath, "settings.json");
            var loadedWorkspaceRoot = _settings.WorkspaceRoot;
            (_hasSavedSettings, _savedWorkspaceExists) = await Task.Run(() => (File.Exists(settingsFilePath), Directory.Exists(loadedWorkspaceRoot)));
            WorkspaceRoot = _settings.WorkspaceRoot;
            AgentExecutable = _settings.AgentExecutable;
            AgentArguments = _settings.AgentArguments;
            AgentProvider = _settings.AgentProvider;
            _initializingSettings = true;
            AgentModel = _settings.AgentModel ?? "";
            AgentReasoningEffort = _settings.AgentProvider == AgentProfile.Muse ? null : _settings.AgentReasoningEffort;
            _effortModel = NormalizeModel(AgentModel);
            _unsupportedSavedEffort = false;
            _hasCatalogForCurrentModel = false;
            // No saved effort means the CLI default; show that choice instead of an empty selection.
            SelectedReasoningEffort = string.IsNullOrWhiteSpace(AgentReasoningEffort) ? ReasoningEffortChoice.Default : null;
            ModelEffortStatus = AgentReasoningEffort is { Length: > 0 } savedEffort
                ? ViewModelText.Get("SavedEffortPending", savedEffort)
                : ViewModelText.Get("UseDefaultCliValue");
            _initializingSettings = false;
            AutoConnectProvider = _settings.AutoConnectProvider;
            UseAppServer = _settings.AgentMode == "app-server";
            MattermostServerUrl = _settings.MattermostServerUrl;
            MattermostBypassProxy = _settings.MattermostBypassProxy;
            MattermostChannelId = _settings.MattermostChannelId;
            MattermostAllowDirectMessages = _settings.MattermostAllowDirectMessages;
            PostConnectionNotice = _settings.PostConnectionNotice;
            MattermostToken = _settings.MattermostToken;
            SlackBotToken = _settings.SlackBotToken;
            SlackAppToken = _settings.SlackAppToken;
            SlackAllowDirectMessages = _settings.SlackAllowDirectMessages;
            DiscordBotToken = _settings.DiscordBotToken;
            MattermostAllowedUserIds = _settings.MattermostAllowedUserIds;
            SlackAllowedUserIds = _settings.SlackAllowedUserIds;
            DiscordAllowedUserIds = _settings.DiscordAllowedUserIds;
            DiscordAllowedGuildIds = _settings.DiscordAllowedGuildIds;
            DiscordAllowedChannelIds = _settings.DiscordAllowedChannelIds;
            DiscordAllowedThreadIds = _settings.DiscordAllowedThreadIds;
            DiscordAllowDirectMessages = _settings.DiscordAllowDirectMessages;
            _ = RefreshAllowedUserDetailsAsync();
            ShareApprovalsInChat = _settings.ShareApprovalsInChat;
            ShareAgentQuestionsInChat = _settings.ShareAgentQuestionsInChat;
            RequireApproval = _settings.RequireApproval;
            AgentPermissionMode = _settings.AgentProvider == AgentProfile.Muse ? "inherit" : _settings.AgentPermissionMode;
            AllowAgentNetwork = _settings.AllowAgentNetwork;
            TrustedWorkspaceRoots = _settings.TrustedWorkspaceRoots;
            ChatApprovalMode = _settings.ChatApprovalMode;
            AutoApproveSwitchCommands = _settings.AutoApproveSwitchCommands;
            ChatResultMode = _settings.ChatResultMode;
            ChatFollowUpMode = _settings.ChatFollowUpMode;
            ChatProgressDetail = _settings.ChatProgressDetail;
            FileAttachmentApprovalMode = _settings.FileAttachmentApprovalMode;
            FileAttachmentScope = _settings.FileAttachmentScope;
            FileAttachmentMaxSizeMb = _settings.FileAttachmentMaxSizeMb;
            FileAttachmentMaxCount = _settings.FileAttachmentMaxCount;
            FileAttachmentMaxTotalSizeMb = _settings.FileAttachmentMaxTotalSizeMb;
            SlackAllowedChannelIds = _settings.SlackAllowedChannelIds;
            SlackAllowedThreadIds = _settings.SlackAllowedThreadIds;
            MattermostAllowedThreadIds = _settings.MattermostAllowedThreadIds;
            InvalidateMattermostUsernameLookup();
            InvalidateMattermostThreadLookup();
            UpdateSavedAgentSummary();
            RefreshSetupStepper();
            StatusTitle = ViewModelText.Get("SettingsLoaded");
            StatusMessage = ViewModelText.Get("SettingsLoadedDetails");
            StatusSeverity = "Success";
            IsStatusOpen = false;
            IsSettingsLoaded = true;
            await LoadAgentConnectionsAsync();
            await RestoreCliVerificationAsync();
        }
        catch (Exception ex)
        {
            _settings = null;
            OnPropertyChanged(nameof(PersistedSettings));
            IsSettingsLoaded = false;
            _hasSavedSettings = false;
            StatusTitle = ViewModelText.Get("SettingsLoadFailed");
            StatusMessage = SettingsStore.IsInvalidChatResultMode(ex)
                ? ViewModelText.Get("ChatResultModeLoadFailed", MrtText.Get("ChatResultMode.Header"))
                : ViewModelText.Get("SettingsLoadRecoveryHelp");
            StatusSeverity = "Error";
            IsStatusOpen = true;
        }
        finally
        {
            _initializingSettings = false;
            _restoringSettingsDraft = false;
            RefreshSettingsDraftChanges(notifyEdited: true);
            IsLoading = false;
        }
        if (IsSettingsLoaded) SettingsSaved?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanReloadSettings))]
    public Task ReloadSettingsAsync() => LoadAsync();

    partial void OnAgentProviderChanged(string value)
    {
        InvalidateModelCatalog();
        if (_isAgentProfileEditor || IsLoading || _restoringSettingsDraft) return;
        UseAppServer = false;
        if (IsBasicProvider) SetAgentPermissionMode("inherit", adjusted: false);
        AgentModel = "";
        AgentReasoningEffort = null;
        AgentExecutable = value switch { "claude" => "claude", "codex" => "codex", "gemini" => "gemini", "github-copilot" => "copilot", "antigravity" => "agy", "kiro" => "kiro-cli", "qwen" => "qwen", "kimi" => "kimi", "muse" => "muse", _ => "" };
        AgentArguments = value switch
        {
            "claude" => "--print --output-format stream-json --verbose", "codex" => "exec --json -",
            "gemini" => AgentProfile.DefaultGeminiArguments, "github-copilot" => AgentProfile.DefaultGitHubCopilotArguments,
            "antigravity" => AgentProfile.DefaultAntigravityArguments, "kiro" => AgentProfile.DefaultKiroArguments, "qwen" => AgentProfile.DefaultQwenArguments, "kimi" => AgentProfile.DefaultKimiArguments, "muse" => AgentProfile.DefaultMuseArguments, _ => ""
        };
    }

    public async Task RefreshStartupAsync()
    {
        var operation = _startupOperations.TryEnter();
        if (operation is null) return;
        CanChangeStartup = false;
        _startupState = null;
        RefreshOverviewStatus();
        try
        {
            ApplyStartupResult(await _startup.GetStateAsync());
        }
        finally
        {
            FinishStartupOperation(operation);
        }
    }

    public async Task ChangeStartupAsync(bool enabled)
    {
        if (!CanChangeStartup || enabled == StartWithWindows) return;
        var operation = _startupOperations.TryEnter();
        if (operation is null) return;
        CanChangeStartup = false;
        _startupState = null;
        StartupStatus = ViewModelText.Get("ChangingStartupSettings");
        RefreshOverviewStatus();
        try
        {
            var result = await _startup.SetEnabledAsync(enabled);
            // A fast OS response must not turn a double-click into enable + disable.
            // Keep the shared guard and disabled control through the settling interval.
            await Task.Delay(TimeSpan.FromMilliseconds(600));
            ApplyStartupResult(result);
        }
        finally
        {
            FinishStartupOperation(operation);
        }
    }

    private void ApplyStartupResult(Startup.StartupTaskStatusResult result)
    {
        _startupState = result.State;
        StartWithWindows = result.IsEnabled;
        StartupStatus = result.Message;
        RefreshOverviewStatus();
    }

    private void FinishStartupOperation(IDisposable operation)
    {
        // A refused change may leave the model value unchanged. Still restore the
        // one-way-bound toggle from the actual result before accepting more input.
        OnPropertyChanged(nameof(StartWithWindows));
        operation.Dispose();
        CanChangeStartup = _startupState is Startup.StartupState.Enabled or Startup.StartupState.Disabled;
    }

    [RelayCommand(CanExecute = nameof(CanSaveSettings))]
    private async Task SaveSettingsAsync()
    {
        _lastSaveSucceeded = false;
        if (!CanSaveSettings()) return;
        _savingSettings = true;
        IsLoading = true;
        var saved = false;
        try
        {
            // Keep the submitted values and their cancellation rollback in the
            // same UI turn, before validation can yield to a pending picker.
            var baseline = _settings!;
            var draft = CreateSettingsSnapshot();
            var pendingChanges = SettingsDraftChanges.Compare(baseline, draft,
                FileAttachmentMaxSizeMb, FileAttachmentMaxCount, FileAttachmentMaxTotalSizeMb);
            var rollback = CaptureSettingsDraftRollback(baseline);
            var attachmentSize = FileAttachmentMaxSizeMb;
            var attachmentCount = FileAttachmentMaxCount;
            var attachmentTotal = FileAttachmentMaxTotalSizeMb;
            var snapshot = draft with
            {
                AgentReasoningEffort = AgentProfile.NormalizeReasoningEffort(AgentReasoningEffort),
                MattermostAllowedUserIds = ChatAccessPolicy.NormalizeAllowedUsers(MattermostAllowedUserIds),
                SlackAllowedUserIds = ChatAccessPolicy.NormalizeAllowedUsers(SlackAllowedUserIds),
                DiscordAllowedUserIds = ChatAccessPolicy.NormalizeDiscordSnowflakes(DiscordAllowedUserIds),
                DiscordAllowedGuildIds = ChatAccessPolicy.NormalizeDiscordSnowflakes(DiscordAllowedGuildIds),
                DiscordAllowedChannelIds = ChatAccessPolicy.NormalizeDiscordSnowflakes(DiscordAllowedChannelIds),
                DiscordAllowedThreadIds = ChatAccessPolicy.NormalizeDiscordSnowflakes(DiscordAllowedThreadIds),
                SlackAllowedChannelIds = ChatAccessPolicy.NormalizeScopes(SlackAllowedChannelIds),
                SlackAllowedThreadIds = ChatAccessPolicy.NormalizeScopes(SlackAllowedThreadIds),
                MattermostAllowedThreadIds = ChatAccessPolicy.NormalizeScopes(MattermostAllowedThreadIds),
                TrustedWorkspaceRoots = draft.TrustedWorkspaceRoots,
                AgentPermissionMode = ExecutionPolicy.NormalizePermissionMode(AgentPermissionMode),
                ChatApprovalMode = ExecutionPolicy.NormalizeChatApprovalMode(ChatApprovalMode),
                AutoApproveSwitchCommands = draft.AutoApproveSwitchCommands &&
                    ExecutionPolicy.NormalizeChatApprovalMode(ChatApprovalMode) is "auto" or "first",
                ChatResultMode = ExecutionPolicy.NormalizeChatResultMode(ChatResultMode),
                ChatFollowUpMode = ChatFollowUpPolicy.Normalize(ChatFollowUpMode),
                ChatProgressDetail = ChatAgentBridge.Core.ChatProgressDetail.Normalize(ChatProgressDetail),
                FileAttachmentApprovalMode = FileAttachmentPolicy.NormalizeMode(FileAttachmentApprovalMode),
                FileAttachmentScope = FileAttachmentPolicy.NormalizeScope(FileAttachmentScope),
                FileAttachmentMaxSizeMb = ToAttachmentLimit(FileAttachmentMaxSizeMb),
                FileAttachmentMaxCount = ToAttachmentLimit(FileAttachmentMaxCount),
                FileAttachmentMaxTotalSizeMb = ToAttachmentLimit(FileAttachmentMaxTotalSizeMb)
            };
            if (_isAgentProfileEditor)
            {
                snapshot = snapshot with
                {
                    TrustedWorkspaceRoots = await Task.Run(() => ExecutionPolicy.NormalizeTrustedRoots(draft.TrustedWorkspaceRoots))
                };
            }
            else if (pendingChanges.Agent)
            {
                snapshot = snapshot with
                {
                    TrustedWorkspaceRoots = await Task.Run(() => ExecutionPolicy.IncludeConfiguredWorkspace(draft.TrustedWorkspaceRoots, draft.WorkspaceRoot))
                };
            }
            else
            {
                // Chat and general settings remain editable if a previously saved workspace
                // is now missing or outside the trusted roots. Preserve the agent profile as-is;
                // agent changes still pass the full workspace trust validation below.
                snapshot = snapshot with
                {
                    WorkspaceRoot = baseline.WorkspaceRoot,
                    AgentExecutable = baseline.AgentExecutable,
                    AgentArguments = baseline.AgentArguments,
                    AgentMode = baseline.AgentMode,
                    AgentProvider = baseline.AgentProvider,
                    AgentModel = baseline.AgentModel,
                    AgentReasoningEffort = baseline.AgentReasoningEffort,
                    RequireApproval = baseline.RequireApproval,
                    AgentPermissionMode = baseline.AgentPermissionMode,
                    AllowAgentNetwork = baseline.AllowAgentNetwork,
                    TrustedWorkspaceRoots = baseline.TrustedWorkspaceRoots
                };
            }
            if (!_isAgentProfileEditor)
            {
                FileAttachmentPolicy.Validate(snapshot);
                if (pendingChanges.Agent)
                {
                    if (string.IsNullOrWhiteSpace(snapshot.WorkspaceRoot) || !Path.IsPathFullyQualified(snapshot.WorkspaceRoot))
                        throw new InvalidOperationException(ViewModelText.Get("WorkspaceMustBeExistingAbsolutePath"));
                    var workspaceValidation = await Task.Run(() =>
                    {
                        var exists = Directory.Exists(snapshot.WorkspaceRoot);
                        return (Exists: exists, Trusted: exists && ExecutionPolicy.IsWorkspaceTrusted(snapshot, snapshot.WorkspaceRoot));
                    });
                    if (!workspaceValidation.Exists)
                        throw new InvalidOperationException(ViewModelText.Get("WorkspaceMustBeExistingAbsolutePath"));
                    if (!workspaceValidation.Trusted)
                        throw new InvalidOperationException(ViewModelText.Get("WorkspaceOutsideTrustedRoots"));
                    if (snapshot.AgentProvider == AgentProfile.Codex && AgentProfile.ResolveProvider(snapshot) == AgentProfile.Custom &&
                        (snapshot.AgentPermissionMode != "inherit" ||
                         snapshot.AgentModel is not null || snapshot.AgentReasoningEffort is not null))
                        throw new InvalidOperationException(ViewModelText.Get("CodexExecutableRequiredForAgentSettings"));
                    _ = AgentProfile.BuildInvocation(snapshot);
                }
            }
            else if (!string.Equals(snapshot.AgentProvider, _agentEditorProvider, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The selected provider changed while this profile was being edited.");
            }
            if (!await ConfirmSensitiveDraftAsync(baseline, snapshot, rollback)) return;
            if (_isAgentProfileEditor)
            {
                var agentDraft = new AgentSettingsDraft(_agentEditorProvider!, snapshot.AgentExecutable,
                    snapshot.AgentArguments, snapshot.AgentMode, snapshot.AgentModel,
                    snapshot.AgentReasoningEffort, snapshot.AgentPermissionMode, snapshot.AllowAgentNetwork);
                var draftStore = _agentSettingsDraftStore ??= new AgentSettingsDraftStore(_settingsStore.DirectoryPath);
                await Task.Run(() => draftStore.SaveAsync(agentDraft));
            }
            else
            {
                await Task.Run(() => _settingsStore.SaveAsync(snapshot));
                await AuditAllowedUserChangesAsync(baseline, snapshot);
            }
            _settings = snapshot;
            OnPropertyChanged(nameof(PersistedSettings));
            AllowSensitiveSettingsConfirmationRetry();
            _hasSavedSettings = true;
            saved = true;
            _lastSaveSucceeded = true;
            // Normalize only the draft that was written. A later edit must remain a draft.
            if (MattermostAllowedUserIds == draft.MattermostAllowedUserIds) MattermostAllowedUserIds = snapshot.MattermostAllowedUserIds;
            if (SlackAllowedUserIds == draft.SlackAllowedUserIds) SlackAllowedUserIds = snapshot.SlackAllowedUserIds;
            if (DiscordAllowedUserIds == draft.DiscordAllowedUserIds) DiscordAllowedUserIds = snapshot.DiscordAllowedUserIds;
            if (DiscordAllowedGuildIds == draft.DiscordAllowedGuildIds) DiscordAllowedGuildIds = snapshot.DiscordAllowedGuildIds;
            if (DiscordAllowedChannelIds == draft.DiscordAllowedChannelIds) DiscordAllowedChannelIds = snapshot.DiscordAllowedChannelIds;
            if (DiscordAllowedThreadIds == draft.DiscordAllowedThreadIds) DiscordAllowedThreadIds = snapshot.DiscordAllowedThreadIds;
            if (SlackAllowedChannelIds == draft.SlackAllowedChannelIds) SlackAllowedChannelIds = snapshot.SlackAllowedChannelIds;
            if (SlackAllowedThreadIds == draft.SlackAllowedThreadIds) SlackAllowedThreadIds = snapshot.SlackAllowedThreadIds;
            if (MattermostAllowedThreadIds == draft.MattermostAllowedThreadIds) MattermostAllowedThreadIds = snapshot.MattermostAllowedThreadIds;
            if (TrustedWorkspaceRoots == draft.TrustedWorkspaceRoots) TrustedWorkspaceRoots = snapshot.TrustedWorkspaceRoots;
            if (AgentPermissionMode == draft.AgentPermissionMode) AgentPermissionMode = snapshot.AgentPermissionMode;
            if (ChatApprovalMode == draft.ChatApprovalMode) ChatApprovalMode = snapshot.ChatApprovalMode;
            if (AutoApproveSwitchCommands == draft.AutoApproveSwitchCommands) AutoApproveSwitchCommands = snapshot.AutoApproveSwitchCommands;
            if (ChatResultMode == draft.ChatResultMode) ChatResultMode = snapshot.ChatResultMode;
            if (ChatFollowUpMode == draft.ChatFollowUpMode) ChatFollowUpMode = snapshot.ChatFollowUpMode;
            if (ChatProgressDetail == draft.ChatProgressDetail) ChatProgressDetail = snapshot.ChatProgressDetail;
            if (FileAttachmentApprovalMode == draft.FileAttachmentApprovalMode) FileAttachmentApprovalMode = snapshot.FileAttachmentApprovalMode;
            if (FileAttachmentScope == draft.FileAttachmentScope) FileAttachmentScope = snapshot.FileAttachmentScope;
            if (FileAttachmentMaxSizeMb.Equals(attachmentSize)) FileAttachmentMaxSizeMb = snapshot.FileAttachmentMaxSizeMb;
            if (FileAttachmentMaxCount.Equals(attachmentCount)) FileAttachmentMaxCount = snapshot.FileAttachmentMaxCount;
            if (FileAttachmentMaxTotalSizeMb.Equals(attachmentTotal)) FileAttachmentMaxTotalSizeMb = snapshot.FileAttachmentMaxTotalSizeMb;
            if (!_isAgentProfileEditor)
            {
                var savedWorkspaceRoot = _settings.WorkspaceRoot;
                _savedWorkspaceExists = await Task.Run(() => Directory.Exists(savedWorkspaceRoot));
            }
            UpdateSavedAgentSummary();
            RefreshSetupStepper();
            SetStatus(ViewModelText.Get("SettingsSaved"), ViewModelText.Get("SettingsSavedReconnect"), "Success");
        }
        catch (Exception ex)
        {
            SetStatus(ViewModelText.Get("SettingsSaveFailed"), ex.Message, "Error");
        }
        finally
        {
            _savingSettings = false;
            RefreshSettingsDraftChanges();
            IsLoading = false;
        }
        if (saved) SettingsSaved?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        if (!CanRun() || _settings is null) return;
        var promptSnapshot = Prompt;
        var claudeResumeSnapshot = LocalClaudeResume;
        var codexResumeSnapshot = LocalCodexResume;
        var qwenResumeSnapshot = LocalQwenResume;
        // Execute the persisted projection even if a delayed picker/catalog callback
        // changes an editor after navigation to the workbench.
        var settingsSnapshot = _settings;
        if (string.IsNullOrWhiteSpace(promptSnapshot))
        {
            SetStatus(ViewModelText.Get("PromptRequired"), ViewModelText.Get("PromptRequiredDetails"), "Warning");
            return;
        }

        IsRunning = true;
        IsCancellationPending = false;
        var cliSignature = CurrentCliSignature();
        if (!await ValidateManualWorkspaceAsync(settingsSnapshot, cliSignature))
        {
            IsRunning = false;
            return;
        }
        if (settingsSnapshot.RequireApproval)
        {
            if (ConfirmExecutionAsync is null)
            {
                SetStatus(ViewModelText.Get("CannotStartExecution"), ViewModelText.Get("CannotStartExecutionDetails"), "Error");
                IsRunning = false;
                return;
            }
            try
            {
                if (!await ConfirmExecutionAsync(settingsSnapshot, promptSnapshot))
                {
                    SetStatus(ViewModelText.Get("ExecutionCancelled"), ViewModelText.Get("ExecutionCancelledAtDialog"), "Informational");
                    IsRunning = false;
                    return;
                }
            }
            catch (Exception ex)
            {
                SetStatus(ViewModelText.Get("ConfirmationDialogFailed"), ex.Message, "Error");
                IsRunning = false;
                return;
            }
        }

        if (_closing) { IsRunning = false; return; }
        // The directory may have been moved or replaced while confirmation was open.
        if (!await ValidateManualWorkspaceAsync(settingsSnapshot, cliSignature)) { IsRunning = false; return; }
        var execution = new ExecutionRecord
        {
            Id = Guid.NewGuid(),
            StartedAt = DateTimeOffset.UtcNow,
            Source = "local",
            WorkspaceRoot = settingsSnapshot.WorkspaceRoot,
            AgentModel = settingsSnapshot.AgentModel,
            AgentReasoningEffort = settingsSnapshot.AgentReasoningEffort,
            Status = "running"
        };
        var runCancellation = new CancellationTokenSource();
        _runCancellation = runCancellation;
        CancelRunCommand.NotifyCanExecuteChanged();
        try
        {
            await _executionHistoryStore.RecordAsync(execution);
        }
        catch
        {
            _executionHistoryStore.EndTracking(execution.Id);
            _runCancellation?.Dispose();
            _runCancellation = null;
            Output = ViewModelText.Get("ExecutionNotStartedHistoryFailed");
            SetStatus(ViewModelText.Get("HistorySaveFailed"), ViewModelText.Get("HistorySaveFailedDetails"), "Error");
            IsRunning = false;
            return;
        }

        var finalStatus = "failed";
        int? exitCode = null;
        string? sessionId = null;
        AgentUsage? usage = null;
        AgentExecutionMetrics? metrics = null;
        var auditWriteFailed = !await TryAppendAuditAsync(execution, "started");
        if (_closing || runCancellation.IsCancellationRequested)
        {
            finalStatus = "cancelled";
            SetStatus(ViewModelText.Get("ExecutionCancelled"), _closing
                ? ViewModelText.Get("ExecutionNotStartedWindowClosed")
                : ViewModelText.Get("ExecutionCancelledBeforeStart"), "Warning");
        }
        else
        {
            Output = ViewModelText.Get("AgentRunning");
            UsageSummary = ViewModelText.Get("UsageWhileRunning");
            SetStatus(ViewModelText.Get("Running"), ViewModelText.Get("CancelExecutionInstruction"), "Informational");
            try
            {
                AgentRunResult result;
                var progress = LiveOutput.Begin();
                try
                {
                    if (settingsSnapshot.AgentMode == "app-server")
                    {
                        var run = await _appServerRunner.RunAsync(settingsSnapshot, promptSnapshot,
                            new AppServerRunOptions(SessionId: codexResumeSnapshot?.Id.ToString("D"),
                                ApprovalHandler: ServerApprovalHandler, InputHandler: ServerInputHandler, Progress: progress,
                                LocalCodexResume: codexResumeSnapshot), runCancellation.Token);
                        result = run.Result;
                        sessionId = run.SessionId;
                    }
                    else result = await _agentRunner.RunWithOptionsAsync(settingsSnapshot, promptSnapshot,
                        new AppServerRunOptions(ApprovalHandler: ServerApprovalHandler, InputHandler: ServerInputHandler, Progress: progress,
                            LocalClaudeResume: claudeResumeSnapshot, LocalQwenResume: qwenResumeSnapshot), runCancellation.Token);
                }
                finally { LiveOutput.Finish(); }
                exitCode = result.ExitCode;
                sessionId ??= result.Claude?.SessionId ?? result.Codex?.SessionId ?? result.CliSession?.SessionId;
                usage = result.Usage;
                metrics = result.Metrics;
                UsageSummary = UsageUi.UsageSummaryFormatter.Format(usage, metrics);
                finalStatus = result.Success ? "completed" : "failed";
                var displayOutput = result.Claude?.FinalMessage ?? result.Codex?.FinalMessage ??
                    (result.CliSession is { } cliSession ? cliSession.FinalMessage ?? "" : result.Output);
                Output = result.Success || string.IsNullOrWhiteSpace(result.Error)
                    ? displayOutput
                    : $"{displayOutput}{(string.IsNullOrEmpty(displayOutput) ? string.Empty : Environment.NewLine)}{result.Error}";
                if (result.HasOutputTruncated) Output += "\n" + ViewModelText.Get("OutputTruncated");
                if (result.Success)
                    SetStatus(ViewModelText.Get("ExecutionCompleted"), ViewModelText.Get("ExitCode", result.ExitCode), "Success");
                else
                {
                    var codexWorkspaceRejected = settingsSnapshot.AgentProvider == AgentProfile.Codex &&
                        ((result.Error?.Contains("Not inside a trusted directory", StringComparison.OrdinalIgnoreCase) ?? false) ||
                         (result.Output?.Contains("Not inside a trusted directory", StringComparison.OrdinalIgnoreCase) ?? false));
                    SetStatus(ViewModelText.Get("ExecutionFailed"),
                        claudeResumeSnapshot is not null && !string.IsNullOrWhiteSpace(result.Error) ? result.Error :
                        codexWorkspaceRejected ? ViewModelText.Get("CodexWorkspaceRejected", settingsSnapshot.WorkspaceRoot)
                            : AgentProfile.IsBasicCliProvider(settingsSnapshot.AgentProvider) && !string.IsNullOrWhiteSpace(result.Error)
                                ? result.Error : ViewModelText.Get("ExitCode", result.ExitCode), "Error");
                }
            }
            catch (OperationCanceledException)
            {
                finalStatus = "cancelled";
                Output = ViewModelText.Get("ExecutionCancelled");
                SetStatus(ViewModelText.Get("ExecutionCancelled"), ViewModelText.Get("AgentProcessStopped"), "Warning");
            }
            catch (Exception ex)
            {
                finalStatus = "failed";
                Output = ex.ToString();
                SetStatus(ViewModelText.Get("ExecutionFailed"), ex.Message, "Error");
            }
        }

        var finalizedRecord = execution with
        {
            FinishedAt = DateTimeOffset.UtcNow,
            Status = finalStatus,
            ExitCode = exitCode,
            SessionId = sessionId,
            Usage = usage,
            Metrics = metrics
        };
        UsageSummary = UsageUi.UsageSummaryFormatter.Format(usage, metrics);
        try
        {
            await _executionHistoryStore.RecordAsync(finalizedRecord, CancellationToken.None);
        }
        catch
        {
            StatusMessage = $"{StatusMessage} {ViewModelText.Get("ExecutionHistoryFinalStateSaveFailed")}";
            StatusSeverity = "Warning";
        }
        auditWriteFailed |= !await TryAppendAuditAsync(finalizedRecord, finalStatus);
        if (auditWriteFailed)
        {
            StatusMessage = $"{StatusMessage} {ViewModelText.Get("AuditRecordSaveFailed")}";
            StatusSeverity = "Warning";
        }
        _executionHistoryStore.EndTracking(execution.Id);
        _runCancellation?.Dispose();
        _runCancellation = null;
        IsRunning = false;
    }

    private async Task<bool> TryAppendAuditAsync(ExecutionRecord execution, string kind)
    {
        try
        {
            await _auditStore.AppendAsync(new AuditEvent(DateTimeOffset.UtcNow, kind, execution.Id,
                execution.Source, execution.ChannelId, execution.ThreadId), CancellationToken.None);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool CanRun() => !_isAgentProfileEditor && !_closing && IsSettingsLoaded && _settings is not null && !IsLoading && !IsRunning &&
        !_unsupportedSavedEffort && !HasUnsavedSettings && !IsSensitiveConfirmationPending && !HasManualWorkspaceError;
    private bool CanSaveSettings() => !_closing && IsSettingsLoaded && !IsLoading && !IsRunning &&
        !_savingSettings && _settings is not null && (!_unsupportedSavedEffort || _isAgentProfileEditor);
    private bool CanReloadSettings() => !IsLoading && !IsRunning;

    private bool CanCancelRun() => IsRunning && _runCancellation is { IsCancellationRequested: false };

    [RelayCommand(CanExecute = nameof(CanCancelRun))]
    private void CancelRun()
    {
        var cancellation = _runCancellation;
        if (cancellation is null || cancellation.IsCancellationRequested) return;
        cancellation.Cancel();
        IsCancellationPending = true;
        LiveOutput.IsCancellationPending = true;
    }

    public void CancelForWindowClose()
    {
        if (_closing) return;
        _closing = true;
        LiveOutput.Dispose();
        CancelMattermostConnectionIdentityCheck();
        CancelMattermostUsernameLookup();
        CancelMattermostThreadLookup();
        CancelSlackLookups();
        _runCancellation?.Cancel();
        CancelCliCheck();
        ModelCatalog.Dispose();
    }

    public void CancelModelCatalogLookup() => ModelCatalog.CancelLookup();

    private void InvalidateModelCatalog()
    {
        if (ModelCatalog is not null)
            ModelCatalog.Invalidate(IsBasicProvider && !SupportsModelCatalog ? ViewModelText.Get(IsCustomProvider ? "BasicModelManagedByCli" : "ManualModelCandidatesUnavailable") : null);
    }

    public void SetMattermostToken(string value)
    {
        var changed = !string.Equals(MattermostToken, value, StringComparison.Ordinal);
        MattermostToken = value;
        if (changed)
        {
            OnPropertyChanged(nameof(MattermostToken));
            InvalidateMattermostConnectionIdentity();
            InvalidateMattermostUsernameLookup();
            InvalidateMattermostThreadLookup();
            RefreshSettingsDraftChanges(notifyEdited: true);
        }
        RefreshSetupStepper();
    }

    private void RefreshSetupStepper()
    {
        if (IsLoading)
        {
            SetupProgressValue = 0;
            SetupStepOneStatus = SetupStepTwoStatus = ViewModelText.Get("LoadingSettingsPeriod");
            SetupStepThreeStatus = ViewModelText.Get("CheckingConnectionState");
            SetupCompletionSummary = ViewModelText.Get("LoadingSettingsPeriod");
            SetupNextAction = ViewModelText.Get("CheckingSavedSettings");
            SetupDraftNotice = "";
            RefreshOverviewStatus();
            return;
        }
        if (!IsSettingsLoaded || _settings is null)
        {
            SetupProgressValue = 0;
            SetupStepOneStatus = ViewModelText.Get("UnableToLoadSettingsReload");
            SetupStepTwoStatus = SetupStepThreeStatus = ViewModelText.Get("UnableToCheckSettings");
            SetupCompletionSummary = ViewModelText.Get("UnableToCheckSettings");
            SetupNextAction = ViewModelText.Get("CheckSettingsFileAndReload");
            SetupDraftNotice = "";
            RefreshOverviewStatus();
            return;
        }

        var agentReady = _hasSavedSettings && !string.IsNullOrWhiteSpace(_settings.AgentExecutable) && !string.IsNullOrWhiteSpace(_settings.WorkspaceRoot) && _savedWorkspaceExists;
        var mattermostCredentials = !string.IsNullOrWhiteSpace(_settings.MattermostServerUrl) && (!string.IsNullOrWhiteSpace(_settings.MattermostChannelId) || _settings.MattermostAllowDirectMessages) && !string.IsNullOrWhiteSpace(_settings.MattermostToken);
        var slackCredentials = !string.IsNullOrWhiteSpace(_settings.SlackBotToken) && !string.IsNullOrWhiteSpace(_settings.SlackAppToken);
        var discordCredentials = !string.IsNullOrWhiteSpace(_settings.DiscordBotToken);
        var mattermostAllowed = AllowedUsersValid(_settings.MattermostAllowedUserIds);
        var slackAllowed = AllowedUsersValid(_settings.SlackAllowedUserIds);
        var discordUsersAllowed = DiscordIdsValid(_settings.DiscordAllowedUserIds);
        var discordGuildRequired = !_settings.DiscordAllowDirectMessages && !HasDiscordIds(_settings.DiscordAllowedGuildIds);
        var discordAllowed = discordUsersAllowed && !discordGuildRequired;
        var connectionReady = (mattermostCredentials && mattermostAllowed) || (slackCredentials && slackAllowed) || (discordCredentials && discordAllowed);
        SetupStepOneStatus = agentReady ? ViewModelText.Get("SetupAgentReady")
            : !_hasSavedSettings || string.IsNullOrWhiteSpace(_settings.WorkspaceRoot) ? ViewModelText.Get("SetupAgentWorkspaceMissing")
            : !_savedWorkspaceExists ? ViewModelText.Get("SetupWorkspaceNotFound")
            : ViewModelText.Get("SetupExecutableMissing");
        SetupStepTwoStatus = connectionReady ? ViewModelText.Get("SetupChatConfigSaved")
            : mattermostCredentials && !mattermostAllowed || slackCredentials && !slackAllowed || discordCredentials && !discordUsersAllowed ? ViewModelText.Get("SetupAllowedUsersMissing")
            : discordCredentials && discordGuildRequired ? ViewModelText.Get("SetupDiscordGuildIdsMissing")
            : agentReady ? ViewModelText.Get("SetupChatConfigMissing")
            : ViewModelText.Get("SetupChatAfterStepOne");
        SetupStepThreeStatus = _chatConnectionConfirmed ? ViewModelText.Get("SetupWaitingForChatRequest")
            : _chatConnectionPreparing ? ViewModelText.Get("SetupConnecting")
            : agentReady && connectionReady ? ViewModelText.Get("SetupConnectSavedDestination")
            : ViewModelText.Get("SetupConnectAfterSaving");
        var completed = (agentReady ? 1 : 0) + (connectionReady ? 1 : 0) + (_chatConnectionConfirmed ? 1 : 0);
        SetupCompletionSummary = ViewModelText.Get("SetupCompletionSummary", completed);
        SetupProgressValue = completed / 3d * 100;
        SetupNextAction = !agentReady ? ViewModelText.Get("NextConfigureAgentWorkspace")
            : !connectionReady ? ViewModelText.Get("NextSaveConnection")
            : !_chatConnectionConfirmed ? ViewModelText.Get("NextConnectToChat")
            : ViewModelText.Get("SetupCompleteReadyForChat");
        SetupDraftNotice = HasUnsavedSettings ? ViewModelText.Get("UnsavedSetupChanges") : "";
        RefreshOverviewStatus();
    }

    // An empty allowed-user list is valid: chat users can ask for access and be approved on this PC.
    private static bool AllowedUsersValid(string value)
    {
        try { _ = ChatAccessPolicy.NormalizeAllowedUsers(value); return true; }
        catch (FormatException) { return false; }
    }

    private static bool DiscordIdsValid(string value)
    {
        try { _ = ChatAccessPolicy.NormalizeDiscordSnowflakes(value); return true; }
        catch (FormatException) { return false; }
    }

    private static bool HasDiscordIds(string value)
    {
        try { return ChatAccessPolicy.NormalizeDiscordSnowflakes(value).Length > 0; }
        catch (FormatException) { return false; }
    }

    private BridgeSettings CreateSettingsSnapshot() => _settings! with
    {
        WorkspaceRoot = WorkspaceRoot.Trim(),
        AgentExecutable = AgentExecutable.Trim(),
        AgentArguments = AgentArguments.Trim(),
        AgentProvider = AgentProvider,
        AgentModel = string.IsNullOrWhiteSpace(AgentModel) ? null : AgentModel.Trim(),
        AgentReasoningEffort = AgentProvider == AgentProfile.Muse ? null : AgentReasoningEffort,
        AutoConnectProvider = AutoConnectProvider,
        AgentMode = UseAppServer ? "app-server" : "exec",
        MattermostServerUrl = MattermostServerUrl.Trim(),
        MattermostBypassProxy = MattermostBypassProxy,
        MattermostChannelId = MattermostChannelId.Trim(),
        MattermostAllowDirectMessages = MattermostAllowDirectMessages,
        PostConnectionNotice = PostConnectionNotice,
        MattermostToken = MattermostToken,
        SlackBotToken = SlackBotToken,
        SlackAppToken = SlackAppToken,
        SlackAllowDirectMessages = SlackAllowDirectMessages,
        DiscordBotToken = DiscordBotToken,
        DiscordAllowedUserIds = DiscordAllowedUserIds,
        DiscordAllowedGuildIds = DiscordAllowedGuildIds,
        DiscordAllowedChannelIds = DiscordAllowedChannelIds,
        DiscordAllowedThreadIds = DiscordAllowedThreadIds,
        DiscordAllowDirectMessages = DiscordAllowDirectMessages,
        MattermostAllowedUserIds = MattermostAllowedUserIds,
        SlackAllowedUserIds = SlackAllowedUserIds,
        ShareApprovalsInChat = ShareApprovalsInChat,
        ShareAgentQuestionsInChat = ShareAgentQuestionsInChat,
        RequireApproval = RequireApproval,
        AgentPermissionMode = AgentProvider == AgentProfile.Muse ? "inherit" : AgentPermissionMode,
        AllowAgentNetwork = AllowAgentNetwork,
        TrustedWorkspaceRoots = TrustedWorkspaceRoots,
        ChatApprovalMode = ChatApprovalMode,
        AutoApproveSwitchCommands = AutoApproveSwitchCommands,
        ChatResultMode = ChatResultMode,
        ChatFollowUpMode = ChatFollowUpMode,
        ChatProgressDetail = ChatProgressDetail,
        FileAttachmentApprovalMode = FileAttachmentApprovalMode,
        FileAttachmentScope = FileAttachmentScope,
        FileAttachmentMaxSizeMb = ToAttachmentDraftLimit(FileAttachmentMaxSizeMb, 1, 100),
        FileAttachmentMaxCount = ToAttachmentDraftLimit(FileAttachmentMaxCount, 1, 10),
        FileAttachmentMaxTotalSizeMb = ToAttachmentDraftLimit(FileAttachmentMaxTotalSizeMb, 1, 100),
        SlackAllowedChannelIds = SlackAllowedChannelIds,
        SlackAllowedThreadIds = SlackAllowedThreadIds,
        MattermostAllowedThreadIds = MattermostAllowedThreadIds
    };

    private static int ToAttachmentLimit(double value)
    {
        if (!double.IsFinite(value) || value != Math.Truncate(value) || value < int.MinValue || value > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(value), ViewModelText.Get("AttachmentLimitsMustBeWholeNumbers"));
        return checked((int)value);
    }

    private static int ToAttachmentDraftLimit(double value, int minimum, int maximum) =>
        !double.IsFinite(value) ? minimum : (int)Math.Clamp(Math.Truncate(value), minimum, maximum);

    private static string PermissionLabel(string value) => value switch
    {
        "read-only" => ViewModelText.Get("PermissionReadOnly"), "workspace-write" => ViewModelText.Get("PermissionWorkspaceWrite"),
        "full-access" => ViewModelText.Get("PermissionFullAccess"), "ask" => ViewModelText.Get("PermissionAsk"), _ => ViewModelText.Get("PermissionCliDefault")
    };
    public ChatFollowUpPolicy.SteerRequirements GetFollowUpSteerRequirements() =>
        ChatFollowUpPolicy.GetSteerRequirements(AgentProvider, UseAppServer, ChatApprovalMode);
    public string CurrentChatApprovalLabel => ChatApprovalLabel(ChatApprovalMode);
    public static string SteerApprovalLabel => ChatApprovalLabel(ChatFollowUpPolicy.SteerApprovalMode);
    public void ApplyFollowUpSteer(ChatFollowUpPolicy.SteerRequirements requirements)
    {
        if (requirements.RequiresAppServer) UseAppServer = true;
        if (requirements.RequiresApprovalChange) ChatApprovalMode = ChatFollowUpPolicy.SteerApprovalMode;
        ChatFollowUpMode = ChatFollowUpPolicy.Steer;
    }
    public bool IsApplyingSettings => _initializingSettings || _restoringSettingsDraft || IsLoading || !IsSettingsLoaded;
    public void RevertFollowUpToQueue() => ChatFollowUpMode = ChatFollowUpPolicy.Queue;
    public void RevertAutoApproveSwitchCommands() => AutoApproveSwitchCommands = false;
    private static string ChatApprovalLabel(string value) => value switch
    { "first" => ViewModelText.Get("ApprovalFirstOnly"), "auto" => ViewModelText.Get("ApprovalAutomatic"), _ => ViewModelText.Get("ApprovalEveryTime") };
    private static string ResultLabel(string value) => value switch
    { "auto" => ViewModelText.Get("ResultAutomatic"), "none" => ViewModelText.Get("ResultDoNotShare"), _ => ViewModelText.Get("ResultManual") };

    // Show the product name ("Codex"), keeping a custom file name visible when one is set.
    private string SavedAgentLabel()
    {
        if (IsCustomProvider) return AgentExecutable;
        var file = Path.GetFileName(AgentExecutable.Trim());
        return file.Contains('.') || AgentExecutable.IndexOfAny(['\\', '/']) >= 0
            ? $"{AgentProviderDisplayName} ({file})"
            : AgentProviderDisplayName;
    }

    private void UpdateSavedAgentSummary()
    {
        RefreshSavedOverview();
        SavedAgentSummary = string.IsNullOrWhiteSpace(AgentExecutable)
            ? ViewModelText.Get("AgentNotConfigured")
            : ViewModelText.Get("SavedAgentSummary", SavedAgentLabel(), string.IsNullOrWhiteSpace(AgentModel) ? ViewModelText.Get("DefaultCliValue") : AgentModel, AgentReasoningEffort ?? ViewModelText.Get("DefaultCliValue"), ViewModelText.Get(UseAppServer ? "InteractiveExecution" : "RunToCompletion"));
        QueueManualWorkspaceValidation();
    }

    private void ApplyCatalogModelSelection(ModelOption option)
    {
        var previous = NormalizeModel(AgentModel);
        _applyingCatalogSelection = true;
        AgentModel = option.Id;
        _applyingCatalogSelection = false;
        if (!string.Equals(previous, NormalizeModel(option.Id), StringComparison.Ordinal))
        {
            AgentReasoningEffort = null;
            _effortModel = NormalizeModel(option.Id);
            _unsupportedSavedEffort = false;
        }
        PopulateGlobalEfforts(option);
    }

    private void PopulateGlobalEfforts(ModelOption? knownModel = null)
    {
        if (_restoringSettingsDraft) return;
        var modelId = NormalizeModel(AgentModel);
        var model = knownModel is not null && string.Equals(knownModel.Id, modelId, StringComparison.Ordinal)
            ? knownModel
            : ModelCatalog.Models.FirstOrDefault(option => string.Equals(option.Id, modelId, StringComparison.Ordinal));
        ReasoningEffortCandidates.Clear();
        ReasoningEffortCandidates.Add(ReasoningEffortChoice.Default);
        _hasCatalogForCurrentModel = model is not null && !ModelCatalog.IsLoading;
        if (model is not null)
            foreach (var effort in model.SupportedReasoningEfforts)
                ReasoningEffortCandidates.Add(new(effort.Id, effort.SelectionLabel));

        if (string.IsNullOrWhiteSpace(AgentReasoningEffort))
        {
            _unsupportedSavedEffort = false;
            SelectedReasoningEffort = ReasoningEffortCandidates[0];
            ModelEffortStatus = ViewModelText.Get("UseDefaultCliValue");
        }
        else if (!_hasCatalogForCurrentModel)
        {
            _unsupportedSavedEffort = false;
            SelectedReasoningEffort = null;
            ModelEffortStatus = ViewModelText.Get("SavedEffortPending", AgentReasoningEffort);
        }
        else
        {
            var selected = ReasoningEffortCandidates.FirstOrDefault(item => string.Equals(item.Id, AgentReasoningEffort, StringComparison.Ordinal));
            SelectedReasoningEffort = selected;
            _unsupportedSavedEffort = selected is null;
            ModelEffortStatus = selected is null
                ? ViewModelText.Get("SavedEffortUnsupported", AgentReasoningEffort)
                : ViewModelText.Get("SavedEffort", selected.SelectionLabel);
        }
        SaveSettingsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSavePendingSettings));
        RunCommand.NotifyCanExecuteChanged();
    }

    private static string? NormalizeModel(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void SetAgentPermissionModeAfterCapabilityLoss() => SetAgentPermissionMode("read-only", adjusted: true);

    private void SetAgentPermissionMode(string value, bool adjusted)
    {
        _agentPermissionModeAdjusted = adjusted;
        _adjustingAgentPermissionMode = true;
        AgentPermissionMode = value;
        _adjustingAgentPermissionMode = false;
        OnPropertyChanged(nameof(AgentPermissionStatus));
    }

    private void SetStatus(string title, string message, string severity)
    {
        StatusTitle = title;
        StatusMessage = message;
        StatusSeverity = severity;
        IsStatusOpen = true;
    }
}

public sealed record ReasoningEffortChoice(string? Id, string SelectionLabel)
{
    public static ReasoningEffortChoice Default { get; } = new(null, ViewModelText.Get("DefaultCliValue"));
    public static ReasoningEffortChoice InheritDefault { get; } = new(null, ViewModelText.Get("InheritAgentSettings"));
}

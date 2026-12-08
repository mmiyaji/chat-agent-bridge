using ChatAgentBridge.Core;
using ChatAgentBridge_Desktop.Localization;
using CommunityToolkit.Mvvm.Input;

namespace ChatAgentBridge_Desktop.Inbox;

public sealed partial class ChatInboxViewModel
{
    private bool _hasCheckedConnectReadiness;
    private string? _startupConnectionProvider;
    private bool _isMattermostReadyToConnect;
    private bool _isSlackReadyToConnect;
    private bool _isDiscordReadyToConnect;

    public bool IsMattermostReadyToConnect => _isMattermostReadyToConnect;
    public bool IsSlackReadyToConnect => _isSlackReadyToConnect;
    public bool IsDiscordReadyToConnect => _isDiscordReadyToConnect;
    public bool HasAnyChatProviderReady => IsMattermostReadyToConnect || IsSlackReadyToConnect || IsDiscordReadyToConnect;
    private string? PrimaryConnectionProvider => InboxConnectionHeader.ChooseProvider(_lastConnectionProvider, _startupConnectionProvider,
        IsSlackReadyToConnect, IsMattermostReadyToConnect, IsDiscordReadyToConnect);

    private InboxConnectionAction ConnectionHeaderAction => InboxConnectionHeader.ChooseAction(_closing, _hasCheckedConnectReadiness,
        IsConnected, IsConnectionActionInProgress || IsExecuting, PrimaryConnectionProvider is not null);

    public bool ShowPrimaryConnectionAction => ConnectionHeaderAction == InboxConnectionAction.Connect;
    public bool ShowManageConnectionAction => ConnectionHeaderAction == InboxConnectionAction.Manage;
    public bool ShowConfigureConnectionAction => ConnectionHeaderAction == InboxConnectionAction.Configure;
    public bool ShowAlternativeSlack => IsSlackReadyToConnect && PrimaryConnectionProvider != "slack";
    public bool ShowAlternativeMattermost => IsMattermostReadyToConnect && PrimaryConnectionProvider != "mattermost";
    public bool ShowAlternativeDiscord => IsDiscordReadyToConnect && PrimaryConnectionProvider != "discord";
    public bool HasAlternativeConnection => ShowAlternativeSlack || ShowAlternativeMattermost || ShowAlternativeDiscord;

    public IAsyncRelayCommand? PrimaryConnectionCommand => PrimaryConnectionProvider switch
    {
        "slack" => ConnectSlackCommand,
        "mattermost" => ConnectMattermostCommand,
        "discord" => ConnectDiscordCommand,
        _ => null
    };

    public string PrimaryConnectionLabel => PrimaryConnectionProvider switch
    {
        "slack" => SlackConnectLabel,
        "mattermost" => MattermostConnectLabel,
        "discord" => DiscordConnectLabel,
        _ => ""
    };

    public string SlackConnectLabel => DesktopText.Get("InboxConnectionConnectProvider", "Slack");
    public string MattermostConnectLabel => DesktopText.Get("InboxConnectionConnectProvider", "Mattermost");
    public string DiscordConnectLabel => DesktopText.Get("InboxConnectionConnectProvider", "Discord");
    public string ConnectionMenuSettingsLabel => DesktopText.Get("InboxConnectionMenuSettings");
    public string ConfigureConnectionLabel => DesktopText.Get("InboxConnectionConfigure");
    public string ManageConnectionLabel => DesktopText.Get("InboxConnectionManage");
    public string DisconnectLabel => MrtText.Get("DisconnectChat.Content");

    private void NotifyConnectionHeader()
    {
        OnPropertyChanged(nameof(PrimaryConnectionLabel));
        OnPropertyChanged(nameof(PrimaryConnectionCommand));
        OnPropertyChanged(nameof(ShowPrimaryConnectionAction));
        OnPropertyChanged(nameof(ShowManageConnectionAction));
        OnPropertyChanged(nameof(ShowConfigureConnectionAction));
        OnPropertyChanged(nameof(ShowAlternativeSlack));
        OnPropertyChanged(nameof(ShowAlternativeMattermost));
        OnPropertyChanged(nameof(ShowAlternativeDiscord));
        OnPropertyChanged(nameof(HasAlternativeConnection));
    }

    private void RefreshConnectionHeaderText()
    {
        OnPropertyChanged(nameof(PrimaryConnectionLabel));
        OnPropertyChanged(nameof(SlackConnectLabel));
        OnPropertyChanged(nameof(MattermostConnectLabel));
        OnPropertyChanged(nameof(DiscordConnectLabel));
        OnPropertyChanged(nameof(ConnectionMenuSettingsLabel));
        OnPropertyChanged(nameof(ConfigureConnectionLabel));
        OnPropertyChanged(nameof(ManageConnectionLabel));
        OnPropertyChanged(nameof(DisconnectLabel));
    }
    public bool ShowChatSetupNotice => !IsInitialConversationLoading && _hasCheckedConnectReadiness &&
        Conversations.Count == 0 && !HasConversationPersistenceWarning && !HasAnyChatProviderReady &&
        !IsConnected && !HasConnectionError && !_closing;
    public string MattermostConnectionSetupHint => IsMattermostReadyToConnect ? "" : DesktopText.Get("ConnectMattermostSetupHint");
    public string SlackConnectionSetupHint => IsSlackReadyToConnect ? "" : DesktopText.Get("ConnectSlackSetupHint");
    public string DiscordConnectionSetupHint => IsDiscordReadyToConnect ? "" : DesktopText.Get("ConnectDiscordSetupHint");

    private bool CanConnectMattermost() => CanConnect("mattermost");
    private bool CanConnectSlack() => CanConnect("slack");
    private bool CanConnectDiscord() => CanConnect("discord");

    private bool CanConnect(string provider) => !_closing && !IsConnected && !IsExecuting &&
        !IsConnectionActionInProgress && _hasCheckedConnectReadiness && IsProviderReady(provider);

    private bool IsProviderReady(string provider) => provider switch
    {
        "mattermost" => _isMattermostReadyToConnect,
        "slack" => _isSlackReadyToConnect,
        "discord" => _isDiscordReadyToConnect,
        _ => false
    };

    private void SetConnectReadiness(BridgeSettings? settings)
    {
        _hasCheckedConnectReadiness = settings is not null;
        _startupConnectionProvider = settings?.AutoConnectProvider;
        _isMattermostReadyToConnect = settings is not null && ChatConnectionReadiness.IsReady(settings, "mattermost");
        _isSlackReadyToConnect = settings is not null && ChatConnectionReadiness.IsReady(settings, "slack");
        _isDiscordReadyToConnect = settings is not null && ChatConnectionReadiness.IsReady(settings, "discord");
        ConnectMattermostCommand.NotifyCanExecuteChanged();
        ConnectSlackCommand.NotifyCanExecuteChanged();
        ConnectDiscordCommand.NotifyCanExecuteChanged();
        ReconnectCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ReconnectHint));
        OnPropertyChanged(nameof(IsMattermostReadyToConnect));
        OnPropertyChanged(nameof(IsSlackReadyToConnect));
        OnPropertyChanged(nameof(IsDiscordReadyToConnect));
        OnPropertyChanged(nameof(HasAnyChatProviderReady));
        OnPropertyChanged(nameof(ShowConnectionSummaryStatus));
        OnPropertyChanged(nameof(ConnectionSummaryStatus));
        NotifyConnectionHeader();
        OnPropertyChanged(nameof(ShowChatSetupNotice));
        OnPropertyChanged(nameof(MattermostConnectionSetupHint));
        OnPropertyChanged(nameof(SlackConnectionSetupHint));
        OnPropertyChanged(nameof(DiscordConnectionSetupHint));
    }
}

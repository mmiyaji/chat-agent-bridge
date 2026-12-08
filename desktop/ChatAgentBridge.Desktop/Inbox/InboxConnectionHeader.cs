namespace ChatAgentBridge_Desktop.Inbox;

internal enum InboxConnectionAction { None, Connect, Manage, Configure }

internal static class InboxConnectionHeader
{
    public static string? ChooseProvider(string? last, string? startup, bool slack, bool mattermost, bool discord)
    {
        bool Ready(string? key) => key switch
        {
            "slack" => slack,
            "mattermost" => mattermost,
            "discord" => discord,
            _ => false
        };

        if (Ready(last)) return last;
        if (Ready(startup)) return startup;
        return slack ? "slack" : mattermost ? "mattermost" : discord ? "discord" : null;
    }

    public static InboxConnectionAction ChooseAction(bool closing, bool checkedReadiness, bool connected, bool busy, bool providerReady)
    {
        if (closing) return InboxConnectionAction.None;
        if (connected) return InboxConnectionAction.Manage;
        if (!checkedReadiness && !busy) return InboxConnectionAction.Configure;
        if (busy) return InboxConnectionAction.Manage;
        return providerReady ? InboxConnectionAction.Connect : InboxConnectionAction.Configure;
    }
}

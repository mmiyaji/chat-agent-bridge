using ChatAgentBridge_Desktop.Inbox;
using ChatAgentBridge_Desktop.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ChatAgentBridge_Desktop;

public sealed partial class MainPage
{
    private Action? _refreshPendingChatBadge;

    // Keep unanswered chat actions visible even when the user is on another page.
    private void InitializePendingBadge()
    {
        var chat = MainNavigation.MenuItems.OfType<NavigationViewItem>().First(item => item.Tag as string == "chat");
        // The sidebar gives labels the item's full width, so keep the badge off the highlight's right edge.
        var badge = new InfoBadge { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetAutomationId(badge, "NavChatPendingBadge");
        chat.InfoBadge = badge;
        void Update()
        {
            var approvals = InboxPage.ViewModel.PendingApprovalCount;
            var hasAttach = InboxPage.ViewModel.HasLocalClaudeAttach;
            var count = approvals + (hasAttach ? 1 : 0);
            badge.Value = count;
            badge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var chatLabel = MrtText.Get("NavChat.Content");
            var approvalsLabel = approvals > 0 ? DesktopText.Get("NavChatPendingBadge", approvals) : null;
            var attachLabel = hasAttach ? DesktopText.Get("NavChatPendingAttach") : null;
            var summary = string.Join(", ", new[] { approvalsLabel, attachLabel }.OfType<string>());
            AutomationProperties.SetName(badge, summary);
            // The NavigationViewItem itself is the keyboard focus target in both pane modes.
            AutomationProperties.SetName(chat, count > 0
                ? DesktopText.Get("NavChatPendingAccessibility", chatLabel, summary)
                : chatLabel);
        }
        InboxPage.ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ChatInboxViewModel.PendingApprovalCount) or nameof(ChatInboxViewModel.HasLocalClaudeAttach))
                Update();
        };
        _refreshPendingChatBadge = Update;
        Update();
    }
}

using ChatAgentBridge.Core;
using ChatAgentBridge.Core.AppServer;
using ChatAgentBridge.Core.ClaudeCode;
using ChatAgentBridge_Desktop.Localization;
using ChatAgentBridge_Desktop.Notifications;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace ChatAgentBridge_Desktop.Inbox;

public sealed partial class ChatInboxPage
{
    private bool _reviewingLocalClaude;
    private string? _localClaudeNotification;

    private void ShowLocalClaudeAttachNotification()
    {
        App.PendingRequestNotifications.Resolve(_localClaudeNotification);
        if (App.PendingRequestNotifications.TryNotifyPendingRequest(PendingNotificationKind.LocalClaudeAttach,
            () => Task.CompletedTask, () => Task.CompletedTask, () => OpenInboxAsync(null), out var token))
            _localClaudeNotification = token;
    }

    private async void DismissLocalClaudeAttach_Click(object sender, RoutedEventArgs args)
    {
        if (ViewModel.LocalClaudeAttach is { } pending) await ViewModel.DeclineLocalClaudeAttachAsync(pending);
    }

    private async void ReviewLocalClaudeAttach_Click(object sender, RoutedEventArgs args)
    {
        if (_reviewingLocalClaude || ViewModel.LocalClaudeAttach is not { } pending) return;
        _reviewingLocalClaude = true;
        try
        {
            ViewModel.LocalClaudeAttachError = "";
            var (current, errorKey) = await ViewModel.InspectLocalClaudeAttachAsync(pending, CancellationToken.None);
            if (current is null)
            {
                if (ReferenceEquals(ViewModel.LocalClaudeAttach, pending))
                    ViewModel.LocalClaudeAttachError = DesktopText.Get(errorKey ?? "ClaudeAttachUnavailable");
                return;
            }
            var provider = AgentProfile.ResolveProvider(current);
            var timeLeft = pending.ExpiresAt - DateTimeOffset.UtcNow;
            if (timeLeft <= TimeSpan.Zero) return;
            using var listDeadline = new CancellationTokenSource(timeLeft);
            var sessions = provider switch
            {
                AgentProfile.Codex => (await new LocalCodexSessions().ListTrustedAsync(current, listDeadline.Token)).Select(LocalSessionChoice.FromCodex).ToArray(),
                AgentProfile.Qwen => (await new LocalQwenSessions().ListTrustedAsync(current, listDeadline.Token)).Select(LocalSessionChoice.FromQwen).ToArray(),
                _ => await Task.Run(() => LocalClaudeSessions.ListTrusted(current).Select(LocalSessionChoice.FromClaude).ToArray(), listDeadline.Token)
            };
            var requester = string.IsNullOrWhiteSpace(pending.Chat.UserDisplayName) ? pending.Chat.UserId
                : $"{pending.Chat.UserDisplayName} ({pending.Chat.UserId})";
            if (!ReferenceEquals(ViewModel.LocalClaudeAttach, pending)) return;
            var choices = LocalClaudeSessionPicker.Create(sessions, "ClaudeAttachSessionList");
            var selectedFolderLabel = new TextBlock
            {
                Text = DesktopText.Get("ClaudeAttachSelectedFolder"),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            };
            var selectedFolder = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            AutomationProperties.SetAutomationId(selectedFolder, "ClaudeAttachSelectedFolder");
            var selectedFolderPanel = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
            selectedFolderPanel.Children.Add(selectedFolderLabel);
            selectedFolderPanel.Children.Add(selectedFolder);
            var closed = new CheckBox
            {
                Content = new TextBlock { Text = DesktopText.Get(provider switch
                {
                    AgentProfile.Codex => "LocalCodexClosed", AgentProfile.Qwen => "LocalQwenClosed", _ => "LocalClaudeClosed"
                }), TextWrapping = TextWrapping.Wrap },
                IsEnabled = sessions.Length != 0
            };
            AutomationProperties.SetAutomationId(closed, "ClaudeAttachClosed");
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
            if (sessions.Length == 0) error.Text = DesktopText.Get(provider == AgentProfile.Qwen
                ? "LocalQwenEmpty" : "ClaudeAttachNoInteractiveSession");
            var body = new StackPanel { Spacing = 12 };
            body.Children.Add(new TextBlock
            {
                Text = DesktopText.Get(provider == AgentProfile.Qwen ? "QwenAttachDetails" : "ClaudeAttachDetails", pending.Chat.Provider switch
                {
                    "mattermost" => "Mattermost", "slack" => "Slack", "discord" => "Discord", _ => ""
                }, requester, pending.Chat.ChannelId, current.WorkspaceRoot,
                provider switch { AgentProfile.Codex => "Codex CLI", AgentProfile.Qwen => "Qwen Code", _ => "Claude Code CLI" }),
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
            });
            body.Children.Add(choices);
            body.Children.Add(selectedFolderPanel);
            if (provider == AgentProfile.Qwen)
                body.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
                    Message = DesktopText.Get("LocalQwenWarningBody") });
            body.Children.Add(closed);
            body.Children.Add(error);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = App.Appearance.RequestedTheme,
                Title = DesktopText.Get("ClaudeAttachTitle"), PrimaryButtonText = DesktopText.Get("ClaudeAttachApprove"),
                CloseButtonText = DesktopText.Get("Cancel"), DefaultButton = ContentDialogButton.Close,
                IsPrimaryButtonEnabled = false, Content = new ScrollViewer { MaxHeight = 380, Content = body }
            };
            AutomationProperties.SetAutomationId(dialog, "ClaudeAttachReview");
            void Refresh() => dialog.IsPrimaryButtonEnabled = choices.SelectedIndex >= 0 && closed.IsChecked == true;
            choices.SelectionChanged += (_, _) =>
            {
                var index = choices.SelectedIndex;
                selectedFolder.Text = index >= 0 ? sessions[index].Workspace : "";
                selectedFolderPanel.Visibility = index >= 0 ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetName(selectedFolder,
                    DesktopText.Get("ClaudeAttachSelectedFolderAccessible", selectedFolder.Text));
                closed.IsChecked = false;
                Refresh();
            };
            closed.Checked += (_, _) => Refresh();
            closed.Unchecked += (_, _) => Refresh();
            TaskCompletionSource? activeApproval = null;
            dialog.PrimaryButtonClick += async (_, e) =>
            {
                var deferral = e.GetDeferral();
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                activeApproval = completed;
                e.Cancel = true;
                try
                {
                    var index = choices.SelectedIndex;
                    if (index < 0 || closed.IsChecked != true) return;
                    choices.IsEnabled = closed.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
                    e.Cancel = !await ViewModel.ApproveLocalSessionAttachAsync(pending, sessions[index]);
                    if (e.Cancel) error.Text = DesktopText.Get("ClaudeAttachUnavailable");
                }
                catch (Exception) { error.Text = DesktopText.Get("ClaudeAttachUnavailable"); }
                finally
                {
                    if (e.Cancel) { choices.IsEnabled = closed.IsEnabled = true; closed.IsChecked = false; }
                    try { deferral.Complete(); }
                    finally { activeApproval = null; completed.TrySetResult(); }
                }
            };
            var dialogClosed = dialog.ShowAsync().AsTask();
            async Task DismissForWindowCloseAsync()
            {
                // An explicit approval already in progress may finish; a window
                // close itself never confirms a pending session selection.
                if (activeApproval is { } approving) await approving.Task;
                if (!dialogClosed.IsCompleted) dialog.Hide();
                await dialogClosed;
            }
            App.Tray.DismissLocalClaudeReviewAsync = DismissForWindowCloseAsync;
            try { await dialogClosed; }
            finally { App.Tray.DismissLocalClaudeReviewAsync = null; }
        }
        catch (Exception)
        {
            if (ReferenceEquals(ViewModel.LocalClaudeAttach, pending))
                ViewModel.LocalClaudeAttachError = DesktopText.Get("ClaudeAttachUnavailable");
        }
        finally { _reviewingLocalClaude = false; }
    }
}

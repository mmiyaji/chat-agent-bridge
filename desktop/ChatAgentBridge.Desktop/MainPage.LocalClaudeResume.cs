using ChatAgentBridge.Core;
using ChatAgentBridge.Core.ClaudeCode;
using ChatAgentBridge_Desktop.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace ChatAgentBridge_Desktop;

public sealed partial class MainPage
{
    private bool _localClaudePickerOpen;

    private async void OpenLocalClaudeSession_Click(object sender, RoutedEventArgs args)
    {
        if (_localClaudePickerOpen || !ViewModel.CanSelectLocalClaudeResume || ViewModel.PersistedSettings is not { } settings)
            return;
        _localClaudePickerOpen = true;
        var useCodex = AgentProfile.ResolveProvider(settings) == AgentProfile.Codex;
        SuspendChatConnectTipForLocalPicker();
        try
        {
            var sessions = await ViewModel.LoadLocalSessionChoicesAsync();
            if (!ViewModel.CanSelectLocalClaudeResume || !ReferenceEquals(settings, ViewModel.PersistedSettings)) return;

            var folderLabel = DesktopText.Get("LocalClaudeWorkspace");
            var path = new TextBlock
            {
                Text = settings.WorkspaceRoot,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            AutomationProperties.SetAutomationId(path, "LocalClaudeWorkspacePath");
            AutomationProperties.SetName(path, DesktopText.Get("LocalClaudeWorkspaceAccessible", settings.WorkspaceRoot));
            var workspace = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = folderLabel, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    path
                }
            };
            var choices = LocalClaudeSessionPicker.Create(sessions, "LocalClaudeSessionList");

            var warning = new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = DesktopText.Get("LocalClaudeWarningTitle"),
                Message = DesktopText.Get(useCodex ? "LocalCodexWarningBody" : "LocalClaudeWarningBody")
            };
            AutomationProperties.SetAutomationId(warning, "LocalClaudeWarning");
            var closed = new CheckBox
            {
                Content = new TextBlock { Text = DesktopText.Get(useCodex ? "LocalCodexClosed" : "LocalClaudeClosed"), TextWrapping = TextWrapping.Wrap },
                IsEnabled = sessions.Count > 0
            };
            AutomationProperties.SetAutomationId(closed, "LocalClaudeClosed");
            var feedback = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
            void SetFeedback(string message)
            {
                feedback.Text = message;
                feedback.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            if (sessions.Count == 0) SetFeedback(DesktopText.Get(useCodex ? "LocalCodexEmpty" : "LocalClaudeEmpty"));

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = App.Appearance.RequestedTheme,
                Title = DesktopText.Get(useCodex ? "LocalCodexTitle" : "LocalClaudeTitle"),
                PrimaryButtonText = DesktopText.Get("LocalClaudeChoose"),
                CloseButtonText = DesktopText.Get("LocalClaudeClose"),
                SecondaryButtonText = DesktopText.Get("LocalClaudeChangeFolder"),
                DefaultButton = ContentDialogButton.Close,
                IsPrimaryButtonEnabled = false,
                Content = new ScrollViewer
                {
                    MaxHeight = 380,
                    Content = new StackPanel
                    {
                        Spacing = 12,
                        Children =
                        {
                            new TextBlock { Text = DesktopText.Get(useCodex ? "LocalCodexUse" : "LocalClaudeUse"), TextWrapping = TextWrapping.Wrap },
                            workspace, choices, feedback, warning, closed
                        }
                    }
                }
            };
            AutomationProperties.SetAutomationId(dialog, "LocalClaudePicker");
            void Refresh() => dialog.IsPrimaryButtonEnabled = choices.SelectedIndex >= 0 && closed.IsChecked == true;
            choices.SelectionChanged += (_, _) => { closed.IsChecked = false; SetFeedback(""); Refresh(); };
            closed.Checked += (_, _) => Refresh();
            closed.Unchecked += (_, _) => Refresh();
            if ((ViewModel.LocalClaudeResume?.Id ?? ViewModel.LocalCodexResume?.Id) is { } selectedId)
            {
                for (var index = 0; index < sessions.Count; index++)
                {
                    if (sessions[index].Id != selectedId) continue;
                    choices.SelectedIndex = index;
                    break;
                }
            }
            dialog.PrimaryButtonClick += async (_, e) =>
            {
                var deferral = e.GetDeferral();
                e.Cancel = true;
                try
                {
                    if (choices.SelectedIndex < 0 || closed.IsChecked != true) return;
                    choices.IsEnabled = closed.IsEnabled = false;
                    var availability = await ViewModel.SelectLocalSessionResumeAsync(sessions[choices.SelectedIndex]);
                    if (availability == LocalClaudeAvailability.Ready) { e.Cancel = false; return; }
                    SetFeedback(DesktopText.Get(availability == LocalClaudeAvailability.InUse
                        ? (useCodex ? "LocalCodexBusy" : "LocalClaudeBusy")
                        : (useCodex ? "LocalCodexUnavailable" : "LocalClaudeUnavailable")));
                    closed.IsChecked = false;
                }
                catch { SetFeedback(DesktopText.Get(useCodex ? "LocalCodexUnavailable" : "LocalClaudeUnavailable")); closed.IsChecked = false; }
                finally
                {
                    choices.IsEnabled = closed.IsEnabled = sessions.Count > 0;
                    deferral.Complete();
                }
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
                await PickWorkspaceFromSettingsAsync("workbench");
        }
        catch
        {
            if (XamlRoot is { } root)
                await new ContentDialog
                {
                    XamlRoot = root, RequestedTheme = App.Appearance.RequestedTheme,
                    Title = DesktopText.Get(useCodex ? "LocalCodexTitle" : "LocalClaudeTitle"),
                    Content = DesktopText.Get(useCodex ? "LocalCodexUnavailable" : "LocalClaudeUnavailable"),
                    CloseButtonText = DesktopText.Get("LocalClaudeClose")
                }.ShowAsync();
        }
        finally { _localClaudePickerOpen = false; }
    }

    private void ClearLocalClaudeSession_Click(object sender, RoutedEventArgs args)
    {
        ViewModel.LocalClaudeResume = null;
        ViewModel.LocalCodexResume = null;
    }
}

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
        SuspendChatConnectTipForLocalPicker();
        try
        {
            var sessions = await ViewModel.LoadLocalClaudeSessionsAsync();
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
            var choices = new ComboBox
            {
                Header = DesktopText.Get("LocalClaudeListLabel"),
                PlaceholderText = DesktopText.Get("LocalClaudeListPlaceholder"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                MaxDropDownHeight = 240,
                IsEnabled = sessions.Count > 0
            };
            foreach (var session in sessions)
                choices.Items.Add(CreateLocalClaudeChoice(session));
            AutomationProperties.SetAutomationId(choices, "LocalClaudeSessionList");

            var warning = new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = DesktopText.Get("LocalClaudeWarningTitle"),
                Message = DesktopText.Get("LocalClaudeWarningBody")
            };
            AutomationProperties.SetAutomationId(warning, "LocalClaudeWarning");
            var closed = new CheckBox
            {
                Content = new TextBlock { Text = DesktopText.Get("LocalClaudeClosed"), TextWrapping = TextWrapping.Wrap },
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
            if (sessions.Count == 0) SetFeedback(DesktopText.Get("LocalClaudeEmpty"));

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = App.Appearance.RequestedTheme,
                Title = DesktopText.Get("LocalClaudeTitle"),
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
                            new TextBlock { Text = DesktopText.Get("LocalClaudeUse"), TextWrapping = TextWrapping.Wrap },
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
            if (ViewModel.LocalClaudeResume is { } selected)
            {
                for (var index = 0; index < sessions.Count; index++)
                {
                    if (sessions[index].Id != selected.Id) continue;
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
                    var availability = await ViewModel.SelectLocalClaudeResumeAsync(sessions[choices.SelectedIndex]);
                    if (availability == LocalClaudeAvailability.Ready) { e.Cancel = false; return; }
                    SetFeedback(DesktopText.Get(availability == LocalClaudeAvailability.InUse
                        ? "LocalClaudeBusy" : "LocalClaudeUnavailable"));
                    closed.IsChecked = false;
                }
                catch { SetFeedback(DesktopText.Get("LocalClaudeUnavailable")); closed.IsChecked = false; }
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
                    Title = DesktopText.Get("LocalClaudeTitle"), Content = DesktopText.Get("LocalClaudeUnavailable"),
                    CloseButtonText = DesktopText.Get("LocalClaudeClose")
                }.ShowAsync();
        }
        finally { _localClaudePickerOpen = false; }
    }

    private static ComboBoxItem CreateLocalClaudeChoice(LocalClaudeSession session)
    {
        var title = session.Title ?? DesktopText.Get("LocalClaudeUntitled");
        var metadata = DesktopText.Get("LocalClaudeSessionMetadata", session.LastUpdated.ToLocalTime().ToString("g"), session.Id.ToString("D")[..8]);
        var titleLine = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis };
        var item = new ComboBoxItem
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    titleLine,
                    new TextBlock { Text = metadata, FontSize = 12, TextWrapping = TextWrapping.Wrap }
                }
            }
        };
        ToolTipService.SetToolTip(titleLine, title);
        AutomationProperties.SetName(item, $"{title}. {metadata}");
        return item;
    }

    private void ClearLocalClaudeSession_Click(object sender, RoutedEventArgs args)
        => ViewModel.LocalClaudeResume = null;
}

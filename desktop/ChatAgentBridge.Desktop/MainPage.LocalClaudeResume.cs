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
        if (_localClaudePickerOpen || !ViewModel.CanSelectLocalClaudeResume) return;
        _localClaudePickerOpen = true;
        try
        {
            var sessions = await ViewModel.LoadLocalClaudeSessionsAsync();
            if (!ViewModel.CanSelectLocalClaudeResume) return;
            var choices = new ComboBox
            {
                Header = DesktopText.Get("LocalClaudeListLabel"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = sessions.Select(session => $"{session.Title ?? DesktopText.Get("LocalClaudeUntitled")} · {session.LastUpdated.ToLocalTime():g} · {session.Id.ToString("D")[..8]}").ToArray(),
                MaxDropDownHeight = 240,
                IsEnabled = sessions.Count > 0
            };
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
            var edits = new CheckBox
            {
                Content = new TextBlock { Text = DesktopText.Get("LocalClaudeAllowEdits"), TextWrapping = TextWrapping.Wrap },
                IsEnabled = sessions.Count > 0
            };
            AutomationProperties.SetAutomationId(edits, "LocalClaudeAllowEdits");
            var feedback = new TextBlock
            {
                Text = sessions.Count == 0 ? DesktopText.Get("LocalClaudeEmpty") : "",
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = App.Appearance.RequestedTheme,
                Title = DesktopText.Get("LocalClaudeTitle"),
                PrimaryButtonText = DesktopText.Get("LocalClaudeChoose"),
                CloseButtonText = DesktopText.Get("LocalClaudeClose"),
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
                            warning, choices, feedback, closed, edits
                        }
                    }
                }
            };
            AutomationProperties.SetAutomationId(dialog, "LocalClaudePicker");
            void Refresh() => dialog.IsPrimaryButtonEnabled = choices.SelectedIndex >= 0 && closed.IsChecked == true;
            choices.SelectionChanged += (_, _) => { closed.IsChecked = false; edits.IsChecked = false; feedback.Text = ""; Refresh(); };
            closed.Checked += (_, _) => Refresh();
            closed.Unchecked += (_, _) => Refresh();
            dialog.PrimaryButtonClick += async (_, e) =>
            {
                var deferral = e.GetDeferral();
                e.Cancel = true;
                try
                {
                    if (choices.SelectedIndex < 0 || closed.IsChecked != true) return;
                    var availability = await ViewModel.SelectLocalClaudeResumeAsync(sessions[choices.SelectedIndex] with { AllowEdits = edits.IsChecked == true });
                    if (availability == LocalClaudeAvailability.Ready) { e.Cancel = false; return; }
                    feedback.Text = DesktopText.Get(availability == LocalClaudeAvailability.InUse
                        ? "LocalClaudeBusy" : "LocalClaudeUnavailable");
                    closed.IsChecked = false;
                }
                catch { feedback.Text = DesktopText.Get("LocalClaudeUnavailable"); closed.IsChecked = false; }
                finally { deferral.Complete(); }
            };
            await dialog.ShowAsync();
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

    private void ClearLocalClaudeSession_Click(object sender, RoutedEventArgs args)
        => ViewModel.LocalClaudeResume = null;
}

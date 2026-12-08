using ChatAgentBridge.Core.ClaudeCode;
using ChatAgentBridge_Desktop.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ChatAgentBridge_Desktop;

internal static class LocalClaudeSessionPicker
{
    public static ComboBox Create(IReadOnlyList<LocalClaudeSession> sessions, string automationId)
    {
        var picker = new ComboBox
        {
            Header = DesktopText.Get("LocalClaudeListLabel"),
            PlaceholderText = DesktopText.Get("LocalClaudeListPlaceholder"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 240,
            IsEnabled = sessions.Count > 0
        };
        AutomationProperties.SetAutomationId(picker, automationId);
        foreach (var session in sessions)
        {
            var title = session.Title ?? DesktopText.Get("LocalClaudeUntitled");
            var metadata = DesktopText.Get("LocalClaudeSessionMetadata", session.LastUpdated.ToLocalTime().ToString("g"),
                session.Id.ToString("D")[..8]);
            var titleLine = new TextBlock { Text = title, MaxWidth = 420, TextTrimming = TextTrimming.CharacterEllipsis };
            var row = new ComboBoxItem
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children = { titleLine, new TextBlock { Text = metadata, FontSize = 12, TextWrapping = TextWrapping.Wrap } }
                }
            };
            ToolTipService.SetToolTip(titleLine, title);
            AutomationProperties.SetName(row, $"{title}. {metadata}");
            picker.Items.Add(row);
        }
        return picker;
    }
}

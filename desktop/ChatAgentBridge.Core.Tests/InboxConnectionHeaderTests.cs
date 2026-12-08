using ChatAgentBridge_Desktop.Inbox;
using Xunit;

namespace ChatAgentBridge.Core.Tests;

public sealed class InboxConnectionHeaderTests
{
    [Theory]
    [InlineData(null, null, false, false, false, null)]
    [InlineData(null, null, true, true, true, "slack")]
    [InlineData(null, "mattermost", true, true, true, "mattermost")]
    [InlineData("discord", "mattermost", true, true, true, "discord")]
    [InlineData("discord", "mattermost", true, true, false, "mattermost")]
    [InlineData("slack", "mattermost", false, false, true, "discord")]
    [InlineData(null, "none", false, true, false, "mattermost")]
    public void PrimaryProviderUsesOnlyReadyConnections(string? last, string? configured, bool slack,
        bool mattermost, bool discord, string? expected) =>
        Assert.Equal(expected, InboxConnectionHeader.ChooseProvider(last, configured, slack, mattermost, discord));

    [Theory]
    [InlineData(false, false, false, false, false, "Configure")]
    [InlineData(false, true, false, false, false, "Configure")]
    [InlineData(false, true, false, false, true, "Connect")]
    [InlineData(false, true, true, false, true, "Manage")]
    [InlineData(false, true, true, true, true, "Manage")]
    [InlineData(false, true, true, false, false, "Manage")]
    [InlineData(false, true, false, true, true, "Manage")]
    [InlineData(false, true, false, true, false, "Manage")]
    [InlineData(true, true, true, false, true, "None")]
    [InlineData(true, true, false, false, true, "None")]
    public void OnlyOneActionIsShownForEachConnectionState(bool closing, bool checkedReadiness, bool connected,
        bool busy, bool providerReady, string expected) =>
        Assert.Equal(expected, InboxConnectionHeader.ChooseAction(closing, checkedReadiness, connected, busy, providerReady).ToString());
}

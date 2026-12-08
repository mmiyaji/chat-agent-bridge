using System.Text.Json;
using ChatAgentBridge.Core;
using ChatAgentBridge.Core.Sessions;
using ChatAgentBridge.Transports;

namespace ChatAgentBridge.Transports.Tests;

public sealed class SlackLocalSessionAttachTests
{
    private const string Root = "1796743119.004200";
    private const string Reply = "1796743121.000001";

    [Theory]
    [InlineData("!cab attach")]
    [InlineData("<@UBOT> attach")]
    [InlineData("  <@UBOT>  AtTaCh \t")]
    public void Only_explicit_dm_root_control_becomes_attach(string value)
    {
        using var envelope = Event(value);
        var request = SlackSocketModeTransport.ParseRequest(Inner(envelope), "UBOT", allowDirectMessages: true);

        Assert.NotNull(request);
        Assert.True(request.IsDirectMessage);
        Assert.Equal(Root, request.ThreadId);
        Assert.Equal(Root, request.MessageId);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796743119).AddTicks(42000), request.ProviderCreatedAt);
        Assert.Equal(ChatControlCommandKind.Attach, ChatControlCommand.Parse(request.Text).Kind);
    }

    [Theory]
    [InlineData("attach", "im", null, "message")]
    [InlineData("attach <@UBOT>", "im", null, "message")]
    [InlineData("<@UOTHER> attach", "im", null, "message")]
    [InlineData("<@UBOT> <@UOTHER> attach", "im", null, "message")]
    [InlineData("<@UBOT> !cab <@UOTHER> attach", "im", null, "message")]
    [InlineData("<@UBOT> attach", "im", Root, "message")]
    [InlineData("<@UBOT> attach", "im", null, "app_mention")]
    [InlineData("<@UBOT> attach", "mpim", null, "app_mention")]
    [InlineData("<@UBOT> attach", "channel", null, "message")]
    [InlineData("<@UBOT> attach", null, null, "message")]
    public void No_other_message_shape_is_a_dm_attach_alias(string value, string? kind, string? thread, string type)
    {
        using var envelope = Event(value, kind, thread, eventType: type);
        var request = SlackSocketModeTransport.ParseRequest(Inner(envelope), "UBOT", allowDirectMessages: true);
        Assert.NotEqual(ChatControlCommandKind.Attach, ChatControlCommand.Parse(request?.Text).Kind);
        if (request is not null && (kind != "im" || type != "message")) Assert.False(request.IsDirectMessage);
    }

    [Fact]
    public void Explicit_attach_inside_a_thread_preserves_both_ids_for_root_rejection()
    {
        using var envelope = Event("!cab attach", thread: Root);
        var request = SlackSocketModeTransport.ParseRequest(Inner(envelope), "UBOT", allowDirectMessages: true);

        Assert.NotNull(request);
        Assert.Equal(ChatControlCommandKind.Attach, ChatControlCommand.Parse(request.Text).Kind);
        Assert.Equal(Root, request.ThreadId);
        Assert.Equal(Reply, request.MessageId);
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("1796743119")]
    [InlineData("1796743119.1234567")]
    [InlineData("253402300800.000000")]
    [InlineData("-1.000000")]
    public void Invalid_message_timestamp_cannot_use_envelopes_event_time_for_expiry(string timestamp)
    {
        using var envelope = Event("!cab attach", timestamp: timestamp);
        var request = SlackSocketModeTransport.ParseRequest(Inner(envelope), "UBOT", allowDirectMessages: true);
        Assert.NotNull(request);
        Assert.Null(request.ProviderCreatedAt);
    }

    [Theory]
    [InlineData("bot_id")]
    [InlineData("bot_profile")]
    public void Bot_authored_events_never_become_attach(string botMarker)
    {
        using var envelope = Event("!cab attach", botMarker: botMarker);
        Assert.Null(SlackSocketModeTransport.ParseRequest(Inner(envelope), "UBOT", allowDirectMessages: true));
    }

    [Fact]
    public async Task Requires_dm_intake_and_existing_allowlist_membership_not_an_access_request()
    {
        using var directory = new TemporaryDirectory();
        var store = new SessionStore(directory.Path);

        foreach (var command in new[] { "!cab attach", "<@UBOT> attach" })
        {
            using var envelope = Event(command);
            var allowed = new BridgeSettings { SlackAllowDirectMessages = true, SlackAllowedUserIds = "U1" };
            Assert.NotNull(await SlackSocketModeTransport.ParseRequestAsync(Inner(envelope), "UBOT", allowed, store));
            Assert.Null(await SlackSocketModeTransport.ParseRequestAsync(Inner(envelope), "UBOT", allowed with { SlackAllowDirectMessages = false }, store));
            Assert.Null(await SlackSocketModeTransport.ParseRequestAsync(Inner(envelope), "UBOT", allowed with { SlackAllowedUserIds = "UOTHER" }, store));
        }
    }

    [Fact]
    public async Task Chat_continuation_waits_for_owner_binding_and_stays_in_exact_thread()
    {
        using var directory = new TemporaryDirectory();
        var settings = new BridgeSettings { SlackAllowDirectMessages = true, SlackAllowedUserIds = "U1,UOTHER" };
        var store = new SessionStore(directory.Path);
        var tracker = new SlackContinuationTracker();
        using var command = Event("<@UBOT> attach");
        using var reply = Event("continue", thread: Root);
        using var otherThread = Event("continue", thread: "1796743100.001001");
        using var otherUser = Event("continue", thread: Root, user: "UOTHER");
        var request = await SlackSocketModeTransport.ParseRequestAsync(Inner(command), "UBOT", settings, store, continuations: tracker);
        Assert.NotNull(request);
        SlackSocketModeTransport.RememberChatContinuation(tracker, request);

        var key = ChatSessionScope.Create("slack", request.ChannelId, Root, "U1");
        Assert.False(tracker.Contains(key));
        Assert.Null(await SlackSocketModeTransport.ParseRequestAsync(Inner(reply), "UBOT", settings, store, continuations: tracker));

        await store.SaveAsync(new SessionBinding(key, directory.Path, "claude", "claude --print",
            Guid.NewGuid().ToString("D"), DateTimeOffset.UtcNow));
        var continuation = await SlackSocketModeTransport.ParseRequestAsync(Inner(reply), "UBOT", settings, store, continuations: tracker);
        Assert.NotNull(continuation);
        Assert.Equal(Root, continuation.ThreadId);
        Assert.Equal("continue", continuation.Text);
        Assert.Null(await SlackSocketModeTransport.ParseRequestAsync(Inner(otherThread), "UBOT", settings, store, continuations: tracker));
        Assert.Null(await SlackSocketModeTransport.ParseRequestAsync(Inner(otherUser), "UBOT", settings, store, continuations: tracker));
    }

    [Theory]
    [InlineData("!cab attach session-id", ChatControlCommandKind.ReservedInvalid)]
    [InlineData("!cab help", ChatControlCommandKind.Help)]
    public void Existing_explicit_command_handling_is_preserved(string text, ChatControlCommandKind kind)
    {
        using var envelope = Event(text);
        var request = SlackSocketModeTransport.ParseRequest(Inner(envelope), "UBOT", allowDirectMessages: true);
        Assert.NotNull(request);
        Assert.Equal(kind, ChatControlCommand.Parse(request.Text).Kind);
    }

    private static JsonElement Inner(JsonDocument doc) => doc.RootElement.GetProperty("payload").GetProperty("event");

    private static JsonDocument Event(string text, string? channelType = "im", string? thread = null,
        string? timestamp = null, string eventType = "message", string user = "U1", string? botMarker = null)
    {
        // Inner message.im shape as delivered in an events_api Socket Mode envelope.
        var evt = new Dictionary<string, object?>
        {
            ["type"] = eventType, ["user"] = user, ["channel"] = "D123", ["text"] = text,
            ["ts"] = timestamp ?? (thread is null ? Root : Reply), ["event_ts"] = Reply
        };
        if (channelType is not null) evt["channel_type"] = channelType;
        if (thread is not null) evt["thread_ts"] = thread;
        if (botMarker is not null) evt[botMarker] = "B123";
        return JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            type = "events_api", envelope_id = "test-envelope",
            payload = new { type = "event_callback", @event = evt }
        }));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("cab-slack-attach-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

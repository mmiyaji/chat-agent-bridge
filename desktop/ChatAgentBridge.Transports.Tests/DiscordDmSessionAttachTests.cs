using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using ChatAgentBridge.Core;
using ChatAgentBridge.Core.Sessions;
using ChatAgentBridge.Transports;

namespace ChatAgentBridge.Transports.Tests;

public sealed class DiscordDmSessionAttachTests
{
    private static readonly Uri ApiBase = new("https://discord.test/api/v10/");
    private const string ChannelId = "123456789012345670";
    private const string Bot = "123456789012345671";
    private const string Owner = "123456789012345672";
    private const string Other = "123456789012345673";
    private const string Root = "123456789012345674";
    private const string BotReply = "123456789012345675";
    private const string Unknown = "123456789012345676";
    private const string Done = "123456789012345677";

    [Theory]
    [InlineData("!cab attach")]
    [InlineData("<@123456789012345671> attach")]
    [InlineData("<@!123456789012345671> ATTACH")]
    public async Task Verified_one_to_one_dm_roots_use_message_identity_and_provider_time(string text)
    {
        await using var fixture = new Fixture(channelType: 1);
        await fixture.StartAsync();
        fixture.Post(Root, text);
        var request = await fixture.ReadAsync();
        Assert.Equal("!cab attach", request.Text);
        Assert.Equal(Root, request.ThreadId);
        Assert.Equal(Root, request.MessageId);
        Assert.Equal(ChannelId, request.ChannelId);
        Assert.Equal(ChannelId, request.SourceChannelId);
        Assert.Equal(Fixture.Timestamp, request.ProviderCreatedAt);
        Assert.True(request.IsDirectMessage);

        await fixture.Transport.ReplyAsync(request, "Received", CancellationToken.None);
        await fixture.Transport.ReplyAsync(request, "Connected", CancellationToken.None);
        var progress = await fixture.Transport.PostProgressAsync(request, "Working", CancellationToken.None);
        await fixture.Transport.UpdateProgressAsync(request, progress, "Updated", CancellationToken.None);
        await fixture.Transport.CompleteProgressAsync(progress);
        Assert.Equal(Root, progress.ThreadId);
        Assert.Equal(5, fixture.Api.Writes.Count);
        foreach (var write in fixture.Api.Writes)
        {
            Assert.StartsWith($"/api/v10/channels/{ChannelId}/messages", write.Path, StringComparison.Ordinal);
            using var payload = JsonDocument.Parse(write.Body);
            if (write.Method == HttpMethod.Post)
            {
                var reference = payload.RootElement.GetProperty("message_reference");
                Assert.Equal(Root, reference.GetProperty("message_id").GetString());
                Assert.Equal(ChannelId, reference.GetProperty("channel_id").GetString());
                Assert.True(reference.GetProperty("fail_if_not_exists").GetBoolean());
            }
            Assert.False(payload.RootElement.GetProperty("allowed_mentions").GetProperty("replied_user").GetBoolean());
        }
    }

    [Fact]
    public async Task Approved_file_uploads_reply_in_the_real_dm_channel()
    {
        await using var fixture = new Fixture(channelType: 1);
        await fixture.StartAsync();
        fixture.Post(Root, "!cab attach");
        var request = await fixture.ReadAsync();

        byte[] contents = Encoding.UTF8.GetBytes("isolated attachment");
        var constructor = typeof(PreparedFileAttachment).GetConstructor(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            binder: null, new[] { typeof(string), typeof(string), typeof(byte[]), typeof(string) }, modifiers: null)!;
        var file = (PreparedFileAttachment)constructor.Invoke(new object?[] { "fixture.txt", "fixture.txt", contents,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(contents)).ToLowerInvariant() });
        await fixture.Transport.UploadFilesAsync(request, [file], CancellationToken.None);

        var write = Assert.Single(fixture.Api.Writes);
        Assert.Equal($"/api/v10/channels/{ChannelId}/messages", write.Path);
        Assert.Contains("payload_json", write.Body, StringComparison.Ordinal);
        Assert.Contains($"\"message_id\":\"{Root}\"", write.Body, StringComparison.Ordinal);
        Assert.Contains($"\"channel_id\":\"{ChannelId}\"", write.Body, StringComparison.Ordinal);
        Assert.Contains("\"replied_user\":false", write.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3, ChannelId, 200)]
    [InlineData(1, "123456789012345699", 200)]
    [InlineData(1, ChannelId, 403)]
    public async Task Group_unknown_and_mismatched_server_channels_cannot_start_attach(
        int channelType, string returnedId, int channelStatus)
    {
        await using var fixture = new Fixture(channelType, returnedId, (HttpStatusCode)channelStatus);
        await fixture.StartAsync();
        fixture.Post(Root, $"<@{Bot}> attach");
        fixture.Post(Unknown, "!cab attach");
        fixture.Post(Done, "!cab check");
        Assert.Equal(Done, (await fixture.ReadAsync()).MessageId);
        Assert.Empty(fixture.Api.Writes);
    }

    [Fact]
    public async Task Guild_and_bot_requests_cannot_enter_dm_attach_scope()
    {
        await using var fixture = new Fixture(channelType: 1);
        await fixture.StartAsync();
        fixture.Post(Root, $"<@{Bot}> attach", guild: Fixture.GuildId);
        fixture.Post("900000000000000008", "!cab attach", guild: Fixture.GuildId);
        fixture.Post(Unknown, "!cab attach", authorIsBot: true);
        fixture.Post(Done, "!cab check");
        Assert.Equal(Done, (await fixture.ReadAsync()).MessageId);
        Assert.Equal(1, fixture.Api.ChannelLookups); // Existing guild-parent lookup only.
        Assert.Empty(fixture.Api.Writes);
    }

    [Fact]
    public async Task Only_explicit_replies_of_the_binding_owner_can_reuse_an_attach_scope()
    {
        await using var fixture = new Fixture(channelType: 1);
        await fixture.StartAsync();

        // A top-level request alone does not establish a binding.
        fixture.Post(Root, "!cab attach");
        Assert.Equal(Root, (await fixture.ReadAsync()).ThreadId);
        fixture.PostReply("900000000000000011", "too early", Root, fixture.HumanRoot());
        fixture.Post("900000000000000012", "!cab ordinary");
        var ordinary = await fixture.ReadAsync();
        Assert.Equal("900000000000000012", ordinary.MessageId);
        Assert.Equal(ChannelId, ordinary.ThreadId);

        var key = ChatSessionScope.Create("discord", ChannelId, Root, Owner);
        await fixture.Sessions.SaveAsync(new SessionBinding(key, fixture.Directory, "claude", "--print", "9af837b2-d797-4269-a142-80fe6a72d0cb",
            DateTimeOffset.UtcNow));
        fixture.Post("900000000000000014", "brand-new DM");
        Assert.Equal(ChannelId, (await fixture.ReadAsync()).ThreadId);
        fixture.PostReply("900000000000000015", "wrong sender", Root, fixture.HumanRoot(), sender: Other);
        fixture.PostReply("900000000000000016", "cross channel", Root, fixture.HumanRoot(), referenceChannel: Unknown);
        fixture.PostReply("900000000000000017", "wrong target", Root, fixture.HumanRoot(id: Unknown));
        fixture.PostReply("900000000000000018", "forward", Root, fixture.HumanRoot(), referenceType: 1);
        fixture.PostReply("900000000000000019", $"<@{Bot}> attach", Root, fixture.HumanRoot());
        fixture.PostReply("900000000000000020", "same owner", Root, fixture.HumanRoot());
        var ownReply = await fixture.ReadAsync();
        Assert.Equal("900000000000000020", ownReply.MessageId);
        Assert.Equal("same owner", ownReply.Text);
        Assert.Equal(Root, ownReply.ThreadId);
        Assert.True(ownReply.IsDirectMessage);

        fixture.PostReply("900000000000000021", "bot confirmation", BotReply, fixture.BotConfirmation());
        var botReply = await fixture.ReadAsync();
        Assert.Equal("900000000000000021", botReply.MessageId);
        Assert.Equal(Root, botReply.ThreadId);
        Assert.True(botReply.IsDirectMessage);

        fixture.PostReply("900000000000000022", "server resolves omitted referenced_message", BotReply, null);
        Assert.Equal("900000000000000022", (await fixture.ReadAsync()).MessageId);
        Assert.Equal(1, fixture.Api.MessageLookups);
        Assert.Equal(1, fixture.Api.ChannelLookups);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        internal const string GuildId = "123456789012345678";
        internal static readonly DateTimeOffset Timestamp = new(2026, 12, 8, 19, 0, 0, TimeSpan.FromHours(9));
        private readonly Socket _socket = new();
        private readonly Channel<ChatRequest> _requests = Channel.CreateUnbounded<ChatRequest>();
        private readonly CancellationTokenSource _lifetime = new(TimeSpan.FromSeconds(12));
        private Task? _run;
        private int _sequence = 1;
        internal readonly string Directory = Path.Combine(Path.GetTempPath(), "cab-discord-attach-" + Guid.NewGuid().ToString("N"));
        internal readonly SessionStore Sessions;
        internal readonly DiscordGatewayTransport Transport;
        internal readonly ApiHandler Api;

        internal Fixture(int channelType, string returnedId = ChannelId, HttpStatusCode status = HttpStatusCode.OK)
        {
            Sessions = new SessionStore(Directory);
            Api = new ApiHandler(channelType, returnedId, status, BotConfirmation());
            Transport = new DiscordGatewayTransport(new HttpClient(Api), ApiBase, socketFactory: _ => _socket, sessions: Sessions);
        }

        internal async Task StartAsync()
        {
            var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Transport.Connected += () => connected.TrySetResult();
            _socket.Post("""{"op":10,"d":{"heartbeat_interval":300000}}""");
            _socket.Post(JsonSerializer.Serialize(new { op = 0, s = 1, t = "READY", d = new
                { session_id = "fixture", resume_gateway_url = "wss://gateway.discord.gg", user = new { id = Bot } } }));
            _run = Transport.RunAsync(new BridgeSettings
            {
                DiscordBotToken = "fixture-token",
                DiscordAllowDirectMessages = true,
                DiscordAllowedUserIds = $"{Owner},{Other}",
                DiscordAllowedGuildIds = GuildId
            }, (request, ct) => _requests.Writer.WriteAsync(request, ct).AsTask(), _lifetime.Token);
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        internal Task<ChatRequest> ReadAsync() => _requests.Reader.ReadAsync(_lifetime.Token).AsTask();

        internal object HumanRoot(string id = Root) => new
            { id, channel_id = ChannelId, author = new { id = Owner }, content = "!cab attach", type = 0 };

        internal object BotConfirmation() => new
        {
            id = BotReply, channel_id = ChannelId, author = new { id = Bot, bot = true }, content = "Connected", type = 19,
            message_reference = new { message_id = Root, channel_id = ChannelId }
        };

        internal void Post(string id, string content, string? guild = null, bool authorIsBot = false)
        {
            var body = new Dictionary<string, object?>
            {
                ["id"] = id, ["channel_id"] = ChannelId, ["author"] = new { id = Owner, bot = authorIsBot },
                ["content"] = content, ["type"] = 0, ["timestamp"] = Timestamp.ToString("O")
            };
            if (guild is not null) body["guild_id"] = guild;
            Dispatch(body);
        }

        internal void PostReply(string id, string content, string target, object? referenced, string sender = Owner,
            string referenceChannel = ChannelId, int referenceType = 0)
        {
            var body = new Dictionary<string, object?>
            {
                ["id"] = id, ["channel_id"] = ChannelId, ["author"] = new { id = sender },
                ["content"] = content, ["type"] = 19, ["timestamp"] = Timestamp.ToString("O"),
                ["message_reference"] = new { message_id = target, channel_id = referenceChannel, type = referenceType }
            };
            if (referenced is not null) body["referenced_message"] = referenced;
            Dispatch(body);
        }

        private void Dispatch(object body) => _socket.Post(JsonSerializer.Serialize(new { op = 0, s = ++_sequence, t = "MESSAGE_CREATE", d = body }));

        public async ValueTask DisposeAsync()
        {
            _lifetime.Cancel();
            if (_run is not null) await _run.WaitAsync(TimeSpan.FromSeconds(5));
            await Transport.DisposeAsync();
            _lifetime.Dispose();
            if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true);
        }
    }

    private sealed class Socket : IDiscordGatewaySocket
    {
        private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
        internal void Post(string data) => _incoming.Writer.TryWrite(data);
        public Task ConnectAsync(CancellationToken token) => Task.CompletedTask;
        public Task SendAsync(string text, CancellationToken token) => Task.CompletedTask;
        public async Task<string?> ReceiveAsync(CancellationToken token) => await _incoming.Reader.ReadAsync(token);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ApiHandler(int channelType, string returnedId, HttpStatusCode status, object botConfirm)
        : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<(HttpMethod Method, string Path, string Body)> Writes = new();
        internal int ChannelLookups;
        internal int MessageLookups;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("Bot fixture-token", request.Headers.Authorization?.ToString());
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get)
            {
                if (path == "/api/v10/gateway/bot") return Json(HttpStatusCode.OK, new { url = "wss://gateway.discord.gg" });
                if (path == $"/api/v10/channels/{ChannelId}")
                {
                    Interlocked.Increment(ref ChannelLookups);
                    return Json(status, new { id = returnedId, type = channelType });
                }
                if (path == $"/api/v10/channels/{ChannelId}/messages/{BotReply}")
                {
                    Interlocked.Increment(ref MessageLookups);
                    return Json(HttpStatusCode.OK, botConfirm);
                }
                throw new InvalidOperationException($"Unexpected test API route: {path}");
            }
            Writes.Enqueue((request.Method, path, await request.Content!.ReadAsStringAsync(ct)));
            return Json(HttpStatusCode.OK, new { id = BotReply });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }
}

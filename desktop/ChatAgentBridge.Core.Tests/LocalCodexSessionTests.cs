using System.Text.Json;
using ChatAgentBridge.Core.AppServer;

namespace ChatAgentBridge.Core.Tests;

public sealed class LocalCodexSessionTests
{
    [Fact]
    public async Task ListsOnlyInteractiveRootThreadsFromTrustedPathsAndUsesBoundedMetadata()
    {
        using var temp = new TempDirectory();
        var workspace = Directory.CreateDirectory(Path.Combine(temp.Path, "work")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(workspace, "child")).FullName;
        var sibling = Directory.CreateDirectory(Path.Combine(temp.Path, "work-other")).FullName;
        var home = Directory.CreateDirectory(Path.Combine(temp.Path, "codex")).FullName;
        var id = Guid.NewGuid();
        var good = Row(id, child, CreateRollout(home, id), name: "Session\nname\u200f");
        var forkId = Guid.NewGuid();
        var privateId = Guid.NewGuid();
        var encodedMismatchId = Guid.NewGuid();
        var badCandidates = new[]
        {
            Row(Guid.NewGuid(), child, CreateRollout(home, Guid.NewGuid())),
            Row(privateId, sibling, CreateRollout(home, privateId)),
            Row(forkId, child, CreateRollout(home, forkId), fork: Guid.NewGuid().ToString("D")),
            Row(encodedMismatchId, child, CreateRollout(Path.Combine(temp.Path, "codex-other"), encodedMismatchId)),
            Row(id, child, CreateRollout(home, id), source: "exec"),
            Row(id, child, CreateRollout(home, id), source: "vscode"),
            Row(id, child, CreateRollout(home, id), source: "appServer"),
            Row(id, child, CreateRollout(home, id), originator: "codex_work_desktop")
        };
        var rpc = new RecordingRpc((method, req) => method == "thread/list"
            ? req.TryGetProperty("cursor", out _)
                ? JsonSerializer.SerializeToElement(new { data = new[] { good, good }, nextCursor = "next" })
                : JsonSerializer.SerializeToElement(new { data = badCandidates, nextCursor = "next" })
            : throw new InvalidOperationException(method));

        var listed = await LocalCodexSessions.ListAsync(rpc, new BridgeSettings
        {
            WorkspaceRoot = workspace, TrustedWorkspaceRoots = workspace
        }, home, CancellationToken.None);

        var session = Assert.Single(listed);
        Assert.Equal(id, session.Id);
        Assert.Equal(child, session.Workspace);
        Assert.Equal(home, session.ConfigDirectory);
        Assert.Equal("Session name", session.Title);
        Assert.Equal(2, rpc.Requests.Count);
        Assert.All(rpc.Requests, c =>
        {
            Assert.Equal("thread/list", c.Method);
            Assert.True(c.Parameters.GetProperty("useStateDbOnly").GetBoolean());
            Assert.False(c.Parameters.GetProperty("archived").GetBoolean());
            Assert.Equal("cli", Assert.Single(c.Parameters.GetProperty("sourceKinds").EnumerateArray()).GetString());
        });
    }

    [Theory]
    [InlineData("active", LocalCodexAvailability.InUse)]
    [InlineData("systemError", LocalCodexAvailability.Unknown)]
    [InlineData("invalid-unknown-status", LocalCodexAvailability.Unknown)]
    public async Task MetadataCheckRefusesBadRuntimeStatus(string status, LocalCodexAvailability expected)
    {
        using var temp = new TempDirectory();
        var home = Directory.CreateDirectory(Path.Combine(temp.Path, "codex")).FullName;
        var workspace = Directory.CreateDirectory(Path.Combine(temp.Path, "work")).FullName;
        var id = Guid.NewGuid();
        var row = Row(id, workspace, CreateRollout(home, id), status: status);
        var rpc = new RecordingRpc((_, _) => JsonSerializer.SerializeToElement(new { thread = row }));
        var state = await LocalCodexSessions.CheckAsync(rpc, new BridgeSettings { WorkspaceRoot = workspace },
            new(id, workspace, home, null, DateTimeOffset.UtcNow), CancellationToken.None, home);
        Assert.Equal(expected, state);
        var request = Assert.Single(rpc.Requests);
        Assert.Equal("thread/read", request.Method);
        Assert.Equal(id.ToString("D"), request.Parameters.GetProperty("threadId").GetString());
        Assert.False(request.Parameters.GetProperty("includeTurns").GetBoolean());
    }

    [Fact]
    public async Task CannotSwapWorkspaceAfterSelectingSession()
    {
        using var temp = new TempDirectory();
        var home = Directory.CreateDirectory(Path.Combine(temp.Path, "codex")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(temp.Path, "work")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(work, "other")).FullName;
        var id = Guid.NewGuid();
        var rpc = new RecordingRpc((_, _) => JsonSerializer.SerializeToElement(new
        {
            thread = Row(id, child, CreateRollout(home, id))
        }));
        var state = await LocalCodexSessions.CheckAsync(rpc, new BridgeSettings { WorkspaceRoot = work },
            new(id, work, home, null, DateTimeOffset.UtcNow), CancellationToken.None, home);
        Assert.Equal(LocalCodexAvailability.NotFound, state);
    }

    [Fact]
    public async Task IdleThreadCannotResumeWhileNativeOwnershipOrOlderRolloutHasAnOpenWriter()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory();
        var home = Directory.CreateDirectory(Path.Combine(temp.Path, "codex")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(temp.Path, "work")).FullName;
        var id = Guid.NewGuid();
        var rollout = CreateRollout(home, id);
        var settings = new BridgeSettings { WorkspaceRoot = work };
        var session = new LocalCodexSession(id, work, home, "no transcript", DateTimeOffset.UtcNow);
        var rpc = new RecordingRpc((_, _) => JsonSerializer.SerializeToElement(new { thread = Row(id, work, rollout) }));
        var owner = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "thread-writer-locks")).FullName, id.ToString("D") + ".lock");
        await File.WriteAllTextAsync(owner, "");
        async Task<LocalCodexAvailability> Check() =>
            await LocalCodexSessions.CheckAsync(rpc, settings, session, CancellationToken.None, home);

        using (File.Open(owner, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            Assert.Equal(LocalCodexAvailability.InUse, await Check());
        using (File.Open(rollout, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            Assert.Equal(LocalCodexAvailability.InUse, await Check());
        Assert.Equal(LocalCodexAvailability.Ready, await Check());
        Assert.Equal("fake history which should not be read", await File.ReadAllTextAsync(rollout));
    }

    [Fact]
    public async Task RunnerNeverResumesOrStartsAfterExactIdMismatch()
    {
        using var temp = new TempDirectory();
        var factory = new UnexpectedFactory();
        using var runner = new CodexAppServerRunner(factory, enableProcessReuse: true);
        var settings = new BridgeSettings { WorkspaceRoot = temp.Path, AgentExecutable = "codex" };
        var oldSession = new LocalCodexSession(Guid.NewGuid(), temp.Path, temp.Path, null, DateTimeOffset.UtcNow);
        var differentId = Guid.NewGuid().ToString("D");

        var result = await runner.RunAsync(settings, "must not run",
            new AppServerRunOptions(SessionId: differentId, LocalCodexResume: oldSession));

        Assert.False(result.Result.Success);
        Assert.False(result.PromptAccepted);
        Assert.Equal(differentId, result.SessionId);
        Assert.Equal(0, factory.StartCount);
    }

    [Fact]
    public async Task CodexCanCanonicalizeWithALocalLongPathPrefixButNotADeviceOrUncPath()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory();
        var home = Directory.CreateDirectory(Path.Combine(temp.Path, "codex")).FullName;
        var work = Directory.CreateDirectory(Path.Combine(temp.Path, "work")).FullName;
        var id = Guid.NewGuid();
        var rollout = CreateRollout(home, id);
        var trusted = new BridgeSettings { WorkspaceRoot = work };
        var variants = new[]
        {
            Row(id, @"\\?\" + work, @"\\?\" + rollout),
            Row(Guid.NewGuid(), @"\\?\UNC\localhost\C$\work", @"\\?\" + rollout),
            Row(Guid.NewGuid(), @"\\.\" + work, @"\\?\" + rollout)
        };
        var rpc = new RecordingRpc((_, _) => JsonSerializer.SerializeToElement(new { data = variants }));
        Assert.Equal(work, Assert.Single(await LocalCodexSessions.ListAsync(rpc, trusted, home, CancellationToken.None)).Workspace);
        Assert.True(LocalCodexSessions.SamePath(work, @"\\?\" + work));
        Assert.False(LocalCodexSessions.SamePath(work, @"\\?\" + work + "."));
    }

    private static JsonElement Row(Guid id, string cwd, string path, string source = "cli", string? fork = null,
        string status = "notLoaded", string? name = null, string originator = "codex-tui") => JsonSerializer.SerializeToElement(new
        {
            id = id.ToString("D"), cwd, path, source, originator, updatedAt = 1796157390, ephemeral = false,
            forkedFromId = fork, status = new { type = status }, name, preview = "", turns = Array.Empty<object>()
        });

    private static string CreateRollout(string home, Guid id)
    {
        var folder = Directory.CreateDirectory(Path.Combine(home, "sessions", "2026", "12", "08")).FullName;
        var path = Path.Combine(folder, $"rollout-2026-12-08T00-00-00-{id:D}.jsonl");
        File.WriteAllText(path, "fake history which should not be read");
        return path;
    }

    private sealed class RecordingRpc(Func<string, JsonElement, JsonElement> reply) : IAppServerRpcClient
    {
        public List<(string Method, JsonElement Parameters)> Requests { get; } = [];
        public event Action<string, JsonElement>? NotificationReceived { add { } remove { } }
        public Func<AppServerServerRequest, CancellationToken, Task<AppServerServerResponse>>? ServerRequestHandler { get; set; }
        public Task<Exception?> Closed => Task.FromResult<Exception?>(null);
        public Task<JsonElement> RequestAsync(string method, object? parameters, CancellationToken cancellationToken = default)
        {
            var payload = JsonSerializer.SerializeToElement(parameters);
            Requests.Add((method, payload));
            return Task.FromResult(reply(method, payload));
        }
        public Task NotifyAsync(string method, object? parameters = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("cab-local-codex-tests-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class UnexpectedFactory : IAppServerProcessFactory
    {
        public int StartCount { get; private set; }
        public Task<IAppServerProcess> StartAsync(string executable, string workspace, CancellationToken cancellationToken = default)
        {
            StartCount++;
            throw new InvalidOperationException("No process should be started after rejected validation.");
        }
    }
}

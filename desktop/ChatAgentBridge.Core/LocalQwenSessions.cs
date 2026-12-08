using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatAgentBridge.Core.ClaudeCode;

namespace ChatAgentBridge.Core;

/// <summary>A local Qwen transcript selected by the user, not a session supplied by chat.</summary>
public sealed record LocalQwenSession(Guid Id, string Workspace, string TranscriptPath, string RuntimeStamp,
    string? Title, DateTimeOffset LastUpdated);

public sealed class LocalQwenSessions
{
    private const string VerifiedVersion = "0.29.6";
    private const int Limit = 200;
    private const int OutputLimit = 2_000_000;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public async Task<IReadOnlyList<LocalQwenSession>> ListTrustedAsync(BridgeSettings settings, CancellationToken token = default)
    {
        try
        {
            if (await GetRuntimeAsync(settings, token).ConfigureAwait(false) is not { } runtime) return [];
            var output = await ListAsync(runtime, token).ConfigureAwait(false);
            return ParseList(output, settings, runtime.Stamp);
        }
        catch (Exception ex) when (IsInspectionFailure(ex)) { return []; }
    }

    public async Task<LocalClaudeAvailability> CheckAsync(BridgeSettings settings, LocalQwenSession selected,
        CancellationToken token = default)
    {
        try
        {
            if (selected.Id == Guid.Empty || !ExecutionPolicy.IsWorkspaceTrusted(settings, selected.Workspace) ||
                await GetRuntimeAsync(settings with { WorkspaceRoot = selected.Workspace }, token).ConfigureAwait(false) is not { } runtime ||
                runtime.Stamp != selected.RuntimeStamp) return LocalClaudeAvailability.NotFound;
            var output = await ListAsync(runtime, token).ConfigureAwait(false);
            var actual = ParseList(output, settings, runtime.Stamp).SingleOrDefault(row => row.Id == selected.Id);
            if (actual is null || !SamePath(actual.Workspace, selected.Workspace) ||
                !SamePath(actual.TranscriptPath, selected.TranscriptPath)) return LocalClaudeAvailability.NotFound;
            // Run this last, as close as possible to launch. It is not a provider-level lock.
            // Qwen's one-shot headless processes may not appear here.
            var live = await ProbeAsync(runtime.Executable, runtime.EntryPoint, runtime.Workspace,
                ["sessions", "ps", "--json"], token).ConfigureAwait(false);
            return live.Error.Trim().Length == 0 ? CheckLiveRecords(live.Output, selected.Id) : LocalClaudeAvailability.Unknown;
        }
        catch (Exception ex) when (IsInspectionFailure(ex)) { return LocalClaudeAvailability.Unknown; }
    }

    internal static IReadOnlyList<LocalQwenSession> ParseList(string output, BridgeSettings settings, string stamp)
    {
        var rows = new List<LocalQwenSession>();
        var ids = new HashSet<Guid>();
        foreach (var line in Lines(output))
        {
            using var json = JsonDocument.Parse(line);
            var row = json.RootElement;
            if (!TryId(row, out var id) || !ids.Add(id)) throw new JsonException("Ambiguous Qwen session listing.");
            var workspace = String(row, "cwd");
            var transcript = String(row, "filePath");
            if (workspace is null || transcript is null ||
                !TryLocalPaths(workspace, transcript, id, settings, out var workPath, out var filePath)) continue;
            var modified = String(row, "mtime");
            if (!DateTimeOffset.TryParse(modified, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var updated)) updated = File.GetLastWriteTimeUtc(filePath);
            // Never use the initial prompt as a title. Listing text stays on this PC.
            var title = String(row, "customTitle");
            if (title is not null)
            {
                title = new string(title.Where(c => !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c)
                    != UnicodeCategory.Format).Take(96).ToArray()).Trim();
                if (title.Length > 0 && char.IsHighSurrogate(title[^1])) title = title[..^1];
            }
            rows.Add(new(id, workPath, filePath, stamp, string.IsNullOrEmpty(title) ? null : title, updated));
        }
        return rows.OrderByDescending(s => s.LastUpdated).ToArray();
    }

    internal static LocalClaudeAvailability CheckLiveRecords(string output, Guid id)
    {
        foreach (var line in Lines(output))
        {
            using var json = JsonDocument.Parse(line);
            var row = json.RootElement;
            if (!TryId(row, out var liveId)) return LocalClaudeAvailability.Unknown;
            if (liveId == id) return LocalClaudeAvailability.InUse;
            if (row.TryGetProperty("managed", out var managed) && managed.ValueKind == JsonValueKind.True) continue;
            if (!row.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var value) || value <= 0 ||
                string.IsNullOrWhiteSpace(String(row, "kind"))) return LocalClaudeAvailability.Unknown;
        }
        return LocalClaudeAvailability.Ready;
    }

    internal static bool SamePath(string left, string right) =>
        Path.IsPathFullyQualified(left) && Path.IsPathFullyQualified(right) &&
        PathComparer.Equals(FullPath(left), FullPath(right));

    private static string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool TryLocalPaths(string workspace, string transcript, Guid id, BridgeSettings settings,
        out string workPath, out string filePath)
    {
        workPath = filePath = "";
        if (!Path.IsPathFullyQualified(workspace) || !Path.IsPathFullyQualified(transcript) ||
            !ExecutionPolicy.IsWorkspaceTrusted(settings, workspace) || !Directory.Exists(workspace)) return false;
        var fullTranscript = FullPath(transcript);
        var fullWorkspace = FullPath(workspace);
        if (OperatingSystem.IsWindows() && (!IsLocalDrive(fullTranscript) || !IsLocalDrive(fullWorkspace))) return false;
        var file = new FileInfo(fullTranscript);
        if (!PathComparer.Equals(file.Name, id.ToString("D") + ".jsonl") || file.Directory is not { } chats ||
            !PathComparer.Equals(chats.Name, "chats") || chats.Parent?.Parent is not { } projects ||
            !PathComparer.Equals(projects.Name, "projects") || !file.Exists) return false;
        // Reject junctions, symlinks, shares and non-regular files as recording evidence.
        if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            return false;
        for (var directory = file.Directory; directory is not null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        for (var directory = new DirectoryInfo(workspace); directory is not null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        workPath = fullWorkspace;
        filePath = file.FullName;
        return true;
    }

    private static bool IsLocalDrive(string path)
    {
        var root = Path.GetPathRoot(path);
        return root is { Length: 3 } && root[1] == ':' && new DriveInfo(root).DriveType == DriveType.Fixed;
    }

    private static async Task<Runtime?> GetRuntimeAsync(BridgeSettings settings, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || settings.AgentMode != "exec" ||
            AgentProfile.ResolveProvider(settings) != AgentProfile.Qwen ||
            ExecutionPolicy.NormalizePermissionMode(settings.AgentPermissionMode) != "inherit" ||
            !Directory.Exists(settings.WorkspaceRoot) ||
            !ExecutionPolicy.IsWorkspaceTrusted(settings, settings.WorkspaceRoot)) return null;
        // Use the same shell-free resolved npm/standalone Qwen package as AgentRunner.
        var qwen = NodeCliPackageResolver.Resolve(AgentProfile.ResolveEffectiveExecutable(settings), AgentProfile.Qwen);
        if (qwen is null || qwen.PackageName != "@qwen-code/qwen-code") return null;
        var workspace = FullPath(settings.WorkspaceRoot);
        var version = await ProbeAsync(qwen.Executable, qwen.EntryPoint, workspace, ["--version"], token).ConfigureAwait(false);
        if (version.Output.Trim() != VerifiedVersion) return null; // Unrecognized subcommands can be interpreted as prompts.
        var stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0',
            qwen.Executable.ToUpperInvariant(), qwen.EntryPoint.ToUpperInvariant(), VerifiedVersion,
            Environment.GetEnvironmentVariable("QWEN_HOME"), Environment.GetEnvironmentVariable("QWEN_RUNTIME_DIR")))));
        return new(qwen.Executable, qwen.EntryPoint, workspace, stamp);
    }

    private static async Task<string> ListAsync(Runtime runtime, CancellationToken token) =>
        (await ProbeAsync(runtime.Executable, runtime.EntryPoint, runtime.Workspace,
            ["sessions", "list", "--json", "--limit", Limit.ToString(CultureInfo.InvariantCulture)], token).ConfigureAwait(false)).Output;

    private static async Task<(string Output, string Error)> ProbeAsync(string executable, string entryPoint, string workspace,
        IReadOnlyList<string> args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workspace,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(entryPoint);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["QWEN_USAGE_STATISTICS_ENABLED"] = "false";
        start.Environment["QWEN_TELEMETRY_ENABLED"] = "false";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        using var process = Process.Start(start) ?? throw new IOException("Qwen inspection did not start.");
        using var kill = deadline.Token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (IsInspectionFailure(ex)) { }
        });
        process.StandardInput.Close();
        try
        {
            var stdout = ReadBoundedAsync(process.StandardOutput, deadline.Token);
            var stderr = ReadBoundedAsync(process.StandardError, deadline.Token);
            // Windows pipe reads can remain blocked if a descendant inherited a handle
            // and the probe parent exited before cancellation could kill its process tree.
            var completed = Task.WhenAll(stdout, stderr, process.WaitForExitAsync(deadline.Token));
            try { await completed.WaitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                _ = completed.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw;
            }
            if (process.ExitCode != 0 || stdout.Result is null || stderr.Result is null)
                throw new IOException("Qwen inspection failed or output exceeded bounds.");
            return (stdout.Result, stderr.Result);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException(); }
    }

    private static async Task<string?> ReadBoundedAsync(StreamReader stream, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[8192];
        bool over = false;
        while (await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is var count && count > 0)
        {
            if (count > OutputLimit - text.Length) over = true;
            if (!over) text.Append(buffer, 0, count);
        }
        return over ? null : text.ToString();
    }

    private static IEnumerable<string> Lines(string output) => output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static string? String(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
    private static bool TryId(JsonElement item, out Guid id) => Guid.TryParseExact(String(item, "sessionId"), "D", out id) && id != Guid.Empty;
    private static bool IsInspectionFailure(Exception ex) => ex is ArgumentException or IOException or UnauthorizedAccessException
        or InvalidOperationException or NotSupportedException or TimeoutException or JsonException or System.ComponentModel.Win32Exception;
    private sealed record Runtime(string Executable, string EntryPoint, string Workspace, string Stamp);
}

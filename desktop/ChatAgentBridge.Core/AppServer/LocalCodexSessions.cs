using System.Text.Json;

namespace ChatAgentBridge.Core.AppServer;

public sealed record LocalCodexSession(
    Guid Id, string Workspace, string ConfigDirectory, string? Title, DateTimeOffset LastUpdated);

public enum LocalCodexAvailability { Ready, InUse, Unknown, NotFound }

/// <summary>Reads bounded, local Codex App Server metadata; never requests previous turns.</summary>
public sealed class LocalCodexSessions(IAppServerProcessFactory? processFactory = null)
{
    private const int PageSize = 50;
    private const int MaxPages = 8;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private readonly IAppServerProcessFactory _processFactory = processFactory ?? new CodexAppServerProcessFactory();

    public static string ConfigDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("CODEX_HOME");
        return Normalize(configured is { Length: > 0 }
            ? configured : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"));
    }

    public async Task<IReadOnlyList<LocalCodexSession>> ListTrustedAsync(BridgeSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();
        var home = ConfigDirectory();
        if (!IsRegularDirectory(Path.Combine(home, "sessions")) || AgentProfile.ResolveProvider(settings) != AgentProfile.Codex) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Deadline);
        try
        {
            var workspace = InspectionWorkspace(settings);
            if (workspace is null) return [];
            await using var process = await _processFactory.StartAsync(settings.AgentExecutable, workspace, timeout.Token)
                .ConfigureAwait(false);
            var initialized = await CodexAppServerRunner.InitializeClientAsync(process.Client, timeout.Token).ConfigureAwait(false);
            if (!HasExpectedServerHome(initialized, home)) throw new InvalidDataException("The Codex server does not use the expected session home.");
            return await ListAsync(process.Client, settings, home, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Codex session discovery timed out.");
        }
    }

    public async Task<LocalCodexAvailability> CheckAsync(BridgeSettings settings, LocalCodexSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(session);
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Deadline);
        try
        {
            if (AgentProfile.ResolveProvider(settings) != AgentProfile.Codex ||
                !SamePath(ConfigDirectory(), session.ConfigDirectory) || !IsTrustedDirectory(settings, session.Workspace))
                return LocalCodexAvailability.NotFound;
            await using var process = await _processFactory.StartAsync(settings.AgentExecutable, session.Workspace, timeout.Token)
                .ConfigureAwait(false);
            var initialized = await CodexAppServerRunner.InitializeClientAsync(process.Client, timeout.Token).ConfigureAwait(false);
            if (!HasExpectedServerHome(initialized, session.ConfigDirectory)) return LocalCodexAvailability.Unknown;
            return await CheckAsync(process.Client, settings, session, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return LocalCodexAvailability.Unknown;
        }
        catch (Exception ex) when (IsInspectionFailure(ex))
        {
            return LocalCodexAvailability.Unknown;
        }
    }

    internal static bool HasExpectedServerHome(JsonElement initialized, string expected) =>
        String(initialized, "codexHome") is { } home && SamePath(home, expected);

    internal static async Task<IReadOnlyList<LocalCodexSession>> ListAsync(IAppServerRpcClient client,
        BridgeSettings settings, string home, CancellationToken cancellationToken)
    {
        var results = new List<LocalCodexSession>();
        var seenIds = new HashSet<Guid>();
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (var page = 0; page < MaxPages && results.Count < PageSize; page++)
        {
            var parameters = new Dictionary<string, object?>
            {
                ["sourceKinds"] = new[] { "cli" },
                ["archived"] = false,
                ["limit"] = PageSize,
                ["sortKey"] = "updated_at",
                ["modelProviders"] = Array.Empty<string>(),
                // Do not request JSONL repair scans for transcripts outside CAB's permitted workspaces.
                ["useStateDbOnly"] = true
            };
            if (cursor is not null) parameters["cursor"] = cursor;
            var response = await client.RequestAsync("thread/list", parameters, cancellationToken).ConfigureAwait(false);
            if (Property(response, "data") is not { ValueKind: JsonValueKind.Array } data)
                throw new InvalidDataException("Codex returned invalid session metadata.");
            foreach (var row in data.EnumerateArray().Take(PageSize))
            {
                if (results.Count >= PageSize) break;
                if (Parse(row, settings, home) is { } candidate && seenIds.Add(candidate.Session.Id))
                    results.Add(candidate.Session);
            }

            cursor = String(response, "nextCursor");
            if (string.IsNullOrEmpty(cursor) || cursor.Length > 4096 || !seenCursors.Add(cursor)) break;
        }
        return results;
    }

    internal static async Task<LocalCodexAvailability> CheckAsync(IAppServerRpcClient client, BridgeSettings settings,
        LocalCodexSession selected, CancellationToken cancellationToken, string? configDirectory = null)
    {
        try
        {
            var home = configDirectory ?? ConfigDirectory();
            if (!SamePath(home, selected.ConfigDirectory) || !IsTrustedDirectory(settings, selected.Workspace))
                return LocalCodexAvailability.NotFound;
            var response = await client.RequestAsync("thread/read", new
            {
                threadId = selected.Id.ToString("D"),
                includeTurns = false
            }, cancellationToken).ConfigureAwait(false);
            var thread = Property(response, "thread");
            if (!HasNoPreviousTurns(thread)) return LocalCodexAvailability.Unknown;
            if (!MatchesSelected(thread, settings, home, selected, out var rolloutPath))
                return LocalCodexAvailability.NotFound;
            var status = String(Property(thread, "status"), "type");
            if (status == "active") return LocalCodexAvailability.InUse;
            if (status is not ("notLoaded" or "idle")) return LocalCodexAvailability.Unknown;
            var owner = CheckWriterOwnership(home, selected.Id);
            return owner == LocalCodexAvailability.Ready ? CheckWriter(rolloutPath!) : owner;
        }
        catch (Exception ex) when (IsInspectionFailure(ex))
        {
            return LocalCodexAvailability.Unknown;
        }
    }

    internal static bool HasNoPreviousTurns(JsonElement row) =>
        Property(row, "turns") is { ValueKind: JsonValueKind.Array } turns && turns.GetArrayLength() == 0;

    internal static bool MatchesSelected(JsonElement row, BridgeSettings settings, string home, LocalCodexSession selected,
        out string? rolloutPath)
    {
        rolloutPath = null;
        if (!SamePath(home, selected.ConfigDirectory) || Parse(row, settings, home) is not { } actual ||
            actual.Session.Id != selected.Id || !SamePath(actual.Session.Workspace, selected.Workspace))
            return false;

        rolloutPath = actual.RolloutPath;
        return true;
    }

    private static Candidate? Parse(JsonElement row, BridgeSettings settings, string home)
    {
        // Check the returned source too. Older servers can ignore unsupported request filters.
        // Positive TUI originator avoids treating a Desktop launched with the "cli" source
        // or an explicit originator override as a regular, user-started terminal session.
        if (String(row, "source") != "cli" ||
            String(row, "originator") is not ("codex-tui" or "codex_cli_rs") ||
            Boolean(row, "ephemeral") ||
            String(row, "parentThreadId") is not null || String(row, "forkedFromId") is not null ||
            !Guid.TryParseExact(String(row, "id"), "D", out var id) || id == Guid.Empty)
            return null;
        if (String(row, "cwd") is not { } cwd || !IsTrustedDirectory(settings, cwd) ||
            String(row, "path") is not { } path || !TryRolloutPath(home, path, id, out var safePath))
            return null;
        if (Property(row, "updatedAt") is not { ValueKind: JsonValueKind.Number } updated ||
            !updated.TryGetInt64(out var seconds) || seconds < 0 || seconds > 253402300799)
            return null;
        var name = CleanTitle(String(row, "name"));
        return new(new(id, Normalize(cwd), home, name ?? CleanTitle(String(row, "preview")),
            DateTimeOffset.FromUnixTimeSeconds(seconds)), safePath!);
    }

    private static string? InspectionWorkspace(BridgeSettings settings)
    {
        if (IsTrustedDirectory(settings, settings.WorkspaceRoot)) return Normalize(settings.WorkspaceRoot);
        return ExecutionPolicy.NormalizeTrustedRoots(settings.TrustedWorkspaceRoots)
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(root => IsTrustedDirectory(settings, root));
    }

    private static bool IsTrustedDirectory(BridgeSettings settings, string path)
    {
        try
        {
            var normalized = Normalize(path);
            return IsRegularDirectory(normalized) && ExecutionPolicy.IsWorkspaceTrusted(settings, normalized);
        }
        catch (Exception ex) when (IsInspectionFailure(ex)) { return false; }
    }

    private static bool TryRolloutPath(string home, string value, Guid id, out string? normalized)
    {
        normalized = null;
        try
        {
            var path = Normalize(value);
            var sessions = Normalize(Path.Combine(home, "sessions"));
            if (!path.StartsWith(sessions + Path.DirectorySeparatorChar, PathComparison)) return false;
            var file = new FileInfo(path);
            if (!file.Name.StartsWith("rollout-", StringComparison.Ordinal) ||
                (!file.Name.EndsWith("-" + id.ToString("D") + ".jsonl", PathComparison) &&
                 !file.Name.EndsWith("-" + id.ToString("D") + ".jsonl.zst", PathComparison)) ||
                (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0 ||
                !file.Exists || file.Directory is not { } directory || !IsRegularDirectory(directory.FullName))
                return false;
            normalized = path;
            return true;
        }
        catch (Exception ex) when (IsInspectionFailure(ex)) { return false; }
    }

    private static bool IsRegularDirectory(string path)
    {
        if (!Directory.Exists(path)) return false;
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    private static LocalCodexAvailability CheckWriterOwnership(string home, Guid id)
    {
        // Codex 0.171's rollout writer holds the supported session's sidecar open for
        // reading and writing through the whole ownership lifetime (writer_lock.rs).
        // Never create or write the sidecar. The native writer lock still owns the
        // atomic resume boundary, since our check releases its handle before resuming.
        var directory = Path.Combine(home, "thread-writer-locks");
        var path = Path.Combine(directory, id.ToString("D") + ".lock");
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) != 0 ||
                !IsRegularDirectory(directory))
                return LocalCodexAvailability.Unknown;
            return CheckWriter(path);
        }
        catch (FileNotFoundException) { return LocalCodexAvailability.Ready; }
        catch (DirectoryNotFoundException) { return LocalCodexAvailability.Ready; }
        catch (Exception ex) when (IsInspectionFailure(ex)) { return LocalCodexAvailability.Unknown; }
    }

    internal static LocalCodexAvailability CheckWriter(string path)
    {
        // Per-server thread status cannot see another terminal. Windows share modes also
        // let us reject an open rollout writer without reading or changing session content.
        // This is best-effort, not a process-wide ownership guarantee. The UI still requires
        // the user to close the original CLI before approval; recheck just before resume.
        if (!OperatingSystem.IsWindows()) return LocalCodexAvailability.Unknown;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return LocalCodexAvailability.Ready;
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        {
            return LocalCodexAvailability.InUse;
        }
        catch (Exception ex) when (IsInspectionFailure(ex))
        {
            return LocalCodexAvailability.Unknown;
        }
    }

    private static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("A fully qualified local path is required.");
        if (OperatingSystem.IsWindows())
        {
            // App Server may persist a canonical Win32 long-path prefix on resume.
            // Strip only the local drive form; never turn a device or UNC path into a local path.
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length >= 7 &&
                char.IsAsciiLetter(path[4]) && path[5] == ':' && path[6] == '\\')
                path = path[4..];
            if (!char.IsAsciiLetter(path[0]) || path.Length < 3 || path[1] != ':' ||
                path[2] is not ('\\' or '/') ||
                path[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
                    .Any(part => part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':')))
                throw new ArgumentException("A fully qualified local drive path is required.");
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal static bool SamePath(string first, string second)
    {
        try { return string.Equals(Normalize(first), Normalize(second), PathComparison); }
        catch (Exception ex) when (IsInspectionFailure(ex)) { return false; }
    }

    private static bool IsInspectionFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or JsonException or InvalidOperationException or
        System.ComponentModel.Win32Exception or System.Security.SecurityException;

    private static JsonElement Property(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var field) ? field : default;
    private static string? String(JsonElement row, string name) =>
        Property(row, name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
    private static bool Boolean(JsonElement row, string name) => Property(row, name).ValueKind == JsonValueKind.True;

    private static string? CleanTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var title = new string(value.Take(160).Select(c => char.IsControl(c) || char.IsSurrogate(c) ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? ' ' : c).ToArray()).Trim();
        return title.Length == 0 ? null : title;
    }

    private sealed record Candidate(LocalCodexSession Session, string RolloutPath);
}

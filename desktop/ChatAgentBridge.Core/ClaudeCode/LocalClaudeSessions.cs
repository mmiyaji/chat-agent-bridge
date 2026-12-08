
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ChatAgentBridge.Core.ClaudeCode;

public sealed record LocalClaudeSession(Guid Id, string Workspace, string ConfigDirectory, string? Title, DateTimeOffset LastUpdated)
{
    // Claude's normal interactive CLI writes "cli"; CAB and headless print mode write "sdk-cli".
    public bool IsInteractiveTerminal { get; init; }
}

public enum LocalClaudeAvailability { Ready, InUse, Unknown, NotFound }

/// <summary>Reads the current user's Claude metadata without running Claude or loading a transcript into the UI.</summary>
public static class LocalClaudeSessions
{
    private const int HeaderLimit = 256 * 1024;
    private const int MaxEntries = 5000;
    private const int RegistryLimit = 64 * 1024;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string ConfigDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(configured)) return Normalize(configured);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Normalize(Path.Combine(home, ".claude"));
    }

    public static IReadOnlyList<LocalClaudeSession> List(string workspace, string? configDirectory = null)
    {
        workspace = Normalize(workspace);
        var config = configDirectory is null ? ConfigDirectory() : Normalize(configDirectory);
        var directory = ProjectDirectory(config, workspace);
        if (!Directory.Exists(directory)) return [];
        EnsureRegularDirectory(directory);
        return new DirectoryInfo(directory).EnumerateFiles("*.jsonl", SearchOption.TopDirectoryOnly)
            .Take(MaxEntries).OrderByDescending(file => file.LastWriteTimeUtc)
            .Select(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "D", out var id)
                ? ReadSession(file.FullName, id, workspace, config) : null)
            .OfType<LocalClaudeSession>().Take(50).ToArray();
    }

    /// <summary>Returns interactive sessions whose recorded folders are still permitted by CAB.</summary>
    public static IReadOnlyList<LocalClaudeSession> ListTrusted(BridgeSettings settings, string? configDirectory = null)
    {
        var config = configDirectory is null ? ConfigDirectory() : Normalize(configDirectory);
        var projects = Path.Combine(config, "projects");
        if (!Directory.Exists(projects)) return [];
        EnsureRegularDirectory(projects);
        var roots = ExecutionPolicy.NormalizeTrustedRoots(settings.TrustedWorkspaceRoots)
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        if (roots.Length == 0 && !string.IsNullOrWhiteSpace(settings.WorkspaceRoot)) roots = [Normalize(settings.WorkspaceRoot)];
        var bucketPrefixes = roots.Where(root => Directory.Exists(root) && ExecutionPolicy.IsWorkspaceTrusted(settings, root))
            .Select(root => BucketName(root)).ToArray();
        if (bucketPrefixes.Length == 0) return [];

        // Claude's encoded bucket is only a prefilter, never proof of a path or trust.
        // Inspect the recent candidate headers, not arbitrary folders on the filesystem.
        var candidates = new List<(FileInfo File, string Bucket)>();
        var directories = new DirectoryInfo(projects).EnumerateDirectories().Take(MaxEntries);
        foreach (var bucket in directories)
        {
            if (!bucketPrefixes.Any(prefix => bucket.Name.Equals(prefix, PathComparison) ||
                    bucket.Name.StartsWith(prefix.EndsWith('-') ? prefix : prefix + '-', PathComparison))) continue;
            if ((bucket.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            foreach (var file in bucket.EnumerateFiles("*.jsonl", SearchOption.TopDirectoryOnly))
            {
                if (candidates.Count >= MaxEntries) break;
                candidates.Add((file, bucket.Name));
            }
            if (candidates.Count >= MaxEntries) break;
        }
        return candidates.OrderByDescending(candidate => candidate.File.LastWriteTimeUtc).Take(500)
            .Select(candidate => Guid.TryParseExact(Path.GetFileNameWithoutExtension(candidate.File.Name), "D", out var id)
                ? ReadSession(candidate.File.FullName, id, config, cwd =>
                    string.Equals(BucketName(cwd), candidate.Bucket, PathComparison) &&
                    ExecutionPolicy.IsWorkspaceTrusted(settings, cwd) && Directory.Exists(cwd), interactiveOnly: true)
                : null)
            .OfType<LocalClaudeSession>().DistinctBy(session => (session.Id, session.Workspace)).Take(50).ToArray();
    }

    public static LocalClaudeAvailability Check(LocalClaudeSession session)
    {
        var current = ConfigDirectory();
        return Check(session, current, IsProcessAlive);
    }

    internal static LocalClaudeAvailability Check(LocalClaudeSession session, string currentConfig,
        Func<int, bool> isProcessAlive)
    {
        try
        {
            if (!SamePath(session.ConfigDirectory, currentConfig)) return LocalClaudeAvailability.NotFound;
            var workspace = Normalize(session.Workspace);
            var bucket = ProjectDirectory(currentConfig, workspace);
            if (!Directory.Exists(bucket)) return LocalClaudeAvailability.NotFound;
            EnsureRegularDirectory(bucket);
            var actual = ReadSession(Path.Combine(bucket, session.Id.ToString("D") + ".jsonl"), session.Id, workspace, currentConfig);
            if (actual is null || session.IsInteractiveTerminal && !actual.IsInteractiveTerminal) return LocalClaudeAvailability.NotFound;

            // Foreground Claude, including an idle terminal, registers here on current Windows builds.
            // An unreadable live registration blocks. Unregistered builds still rely on the user's explicit close confirmation.
            var registry = Path.Combine(currentConfig, "sessions");
            if (!Directory.Exists(registry)) return LocalClaudeAvailability.Unknown;
            EnsureRegularDirectory(registry);
            var count = 0;
            foreach (var file in new DirectoryInfo(registry).EnumerateFiles("*.json", SearchOption.TopDirectoryOnly))
            {
                if (++count > MaxEntries) return LocalClaudeAvailability.Unknown;
                if (!int.TryParse(Path.GetFileNameWithoutExtension(file.Name), out var pid) || pid <= 0 || !isProcessAlive(pid))
                    continue;
                if (!IsRegularFile(file) || file.Length > RegistryLimit) return LocalClaudeAvailability.Unknown;
                using var stream = OpenRead(file.FullName);
                using var data = JsonDocument.Parse(ReadBounded(stream, RegistryLimit + 1, requireComplete: true));
                var registration = data.RootElement;
                if (registration.ValueKind != JsonValueKind.Object ||
                    !registration.TryGetProperty("pid", out var registeredPid) || !registeredPid.TryGetInt32(out var value) || value != pid ||
                    !Guid.TryParse(Field(registration, "sessionId"), out var registeredId))
                    return LocalClaudeAvailability.Unknown;
                if (registeredId == session.Id) return LocalClaudeAvailability.InUse;
            }
            return LocalClaudeAvailability.Ready;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return LocalClaudeAvailability.Unknown;
        }
    }

    internal static bool SamePath(string left, string right) => string.Equals(Normalize(left), Normalize(right), PathComparison);

    private static string Normalize(string value)
    {
        if (!Path.IsPathFullyQualified(value)) throw new ArgumentException("A fully qualified local path is required.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    private static string ProjectDirectory(string config, string workspace)
    {
        // Claude stores platform path separators and punctuation as hyphens.
        // Never trust the bucket name alone; different paths can have the same encoding.
        return Path.Combine(config, "projects", BucketName(workspace));
    }

    private static string BucketName(string workspace) =>
        new(workspace.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());

    private static void EnsureRegularDirectory(string path)
    {
        for (DirectoryInfo? entry = new(path); entry is not null; entry = entry.Parent)
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked session directories are not supported.");
        }
    }

    private static bool IsRegularFile(FileInfo file) => file.Exists &&
        (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0;

    private static LocalClaudeSession? ReadSession(string path, Guid id, string workspace, string config) =>
        ReadSession(path, id, config, cwd => SamePath(cwd, workspace));

    private static LocalClaudeSession? ReadSession(string path, Guid id, string config,
        Func<string, bool> isWorkspaceAllowed, bool interactiveOnly = false)
    {
        try
        {
            var file = new FileInfo(path);
            if (!IsRegularFile(file)) return null;
            using var stream = OpenRead(path);
            var header = Encoding.UTF8.GetString(ReadBounded(stream, HeaderLimit, requireComplete: false));
            string? title = null;
            foreach (var raw in header.Split('\n'))
            {
                var line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0) continue;
                JsonDocument entry;
                try { entry = JsonDocument.Parse(line); }
                catch (JsonException) { continue; }
                using (entry)
                {
                    var row = entry.RootElement;
                    if (!Guid.TryParse(Field(row, "sessionId"), out var recordId) || recordId != id) continue;
                    var type = Field(row, "type");
                    if (type == "custom-title" && Field(row, "customTitle") is { } named) title = CleanTitle(named);
                    if (type != "user" || Field(row, "cwd") is not { } cwd) continue;
                    if (row.TryGetProperty("isSidechain", out var sidechain) && sidechain.ValueKind == JsonValueKind.True) continue;
                    var workspace = Normalize(cwd);
                    var interactive = Field(row, "entrypoint") == "cli";
                    if (interactiveOnly && !interactive || !isWorkspaceAllowed(workspace)) return null;
                    return new(id, workspace, config, title ?? ReadPromptLabel(row), new DateTimeOffset(file.LastWriteTimeUtc))
                    {
                        IsInteractiveTerminal = interactive
                    };
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    private static string? ReadPromptLabel(JsonElement row)
    {
        if (!row.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("content", out var content)) return null;
        if (content.ValueKind == JsonValueKind.String) return CleanTitle(content.GetString()!);
        if (content.ValueKind != JsonValueKind.Array) return null;
        foreach (var block in content.EnumerateArray())
            if (Field(block, "type") == "text" && Field(block, "text") is { } text)
                return CleanTitle(text);
        return null;
    }

    private static string? CleanTitle(string name)
    {
        var safe = new string(name.Take(120).Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
        return string.IsNullOrEmpty(safe) ? null : safe;
    }

    private static string? Field(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static byte[] ReadBounded(Stream stream, int limit, bool requireComplete)
    {
        var bytes = new byte[limit];
        var length = stream.ReadAtLeast(bytes, limit, throwOnEndOfStream: false);
        if (requireComplete && length == limit) throw new IOException("Claude registry record exceeded its read limit.");
        return bytes[..length];
    }

    private static bool IsProcessAlive(int pid)
    {
        try { using var proc = Process.GetProcessById(pid); return !proc.HasExited; }
        catch (ArgumentException) { return false; }
    }

}

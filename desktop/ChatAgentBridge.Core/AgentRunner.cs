using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ChatAgentBridge.Core.Localization;
using ChatAgentBridge.Core.Sessions;
using ChatAgentBridge.Core.AppServer;

namespace ChatAgentBridge.Core;

public sealed record AgentRunResult(bool Success, int ExitCode, string Output, string Error,
    CodexOutput? Codex = null, bool HasOutputTruncated = false)
{
    public ClaudeOutput? Claude { get; init; }
    public CliSessionOutput? CliSession { get; init; }
    public AgentUsage? Usage { get; init; }
    public AgentExecutionMetrics? Metrics { get; init; }
}

public interface IAgentRunner
{
    Task<AgentRunResult> RunAsync(BridgeSettings settings, string prompt, CancellationToken cancellationToken = default);

    Task<AgentRunResult> RunAsync(BridgeSettings settings, string prompt,
        IProgress<AgentRunProgress>? progress, CancellationToken cancellationToken = default)
        => RunAsync(settings, prompt, cancellationToken);

    Task<AgentRunResult> RunAsync(BridgeSettings settings, string prompt,
        IProgress<AgentRunProgress>? progress, Action<IActiveAgentTurn?>? activeTurnChanged,
        CancellationToken cancellationToken = default)
        => RunAsync(settings, prompt, progress, cancellationToken);

    Task<AgentRunResult> RunWithOptionsAsync(BridgeSettings settings, string prompt, AppServerRunOptions options,
        CancellationToken cancellationToken = default)
        => RunAsync(settings, prompt, options.Progress, options.ActiveTurnChanged, cancellationToken);
}

public sealed class AgentRunner : IAgentRunner
{
    private const int MaxCapturedCharacters = 1_000_000;

    public Task<AgentRunResult> RunAsync(BridgeSettings settings, string prompt,
        CancellationToken cancellationToken = default)
        => RunAsync(settings, prompt, progress: null, activeTurnChanged: null, cancellationToken);

    public async Task<AgentRunResult> RunAsync(BridgeSettings settings, string prompt,
        IProgress<AgentRunProgress>? progress, CancellationToken cancellationToken = default)
        => await RunAsync(settings, prompt, progress, activeTurnChanged: null, cancellationToken).ConfigureAwait(false);

    public async Task<AgentRunResult> RunAsync(BridgeSettings settings, string prompt,
        IProgress<AgentRunProgress>? progress, Action<IActiveAgentTurn?>? activeTurnChanged,
        CancellationToken cancellationToken = default)
        => await Task.Run(() => RunCoreAsync(settings, prompt, progress, activeTurnChanged, null, cancellationToken), cancellationToken).ConfigureAwait(false);

    public async Task<AgentRunResult> RunWithOptionsAsync(BridgeSettings settings, string prompt, AppServerRunOptions options,
        CancellationToken cancellationToken = default)
        => await Task.Run(() => RunCoreAsync(settings, prompt, options?.Progress, options?.ActiveTurnChanged, options, cancellationToken), cancellationToken).ConfigureAwait(false);

    private async Task<AgentRunResult> RunCoreAsync(BridgeSettings settings, string prompt,
        IProgress<AgentRunProgress>? progress, Action<IActiveAgentTurn?>? activeTurnChanged,
        AppServerRunOptions? options, CancellationToken cancellationToken)
    {
        var totalTimer = Stopwatch.StartNew();
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(prompt);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(settings.WorkspaceRoot))
            throw new ArgumentException("A workspace directory is required.", nameof(settings));
        var workspace = Path.GetFullPath(settings.WorkspaceRoot);
        if (!System.IO.Directory.Exists(workspace))
            throw new DirectoryNotFoundException($"Workspace directory does not exist: {workspace}");
        if (!ExecutionPolicy.IsWorkspaceTrusted(settings, workspace))
            throw new InvalidOperationException(CoreText.Get("TrustedWorkspaceRequired"));
        if (string.IsNullOrWhiteSpace(settings.AgentExecutable))
            throw new ArgumentException("An agent executable is required.", nameof(settings));

        var queueTimer = Stopwatch.StartNew();
        using var workspaceLease = await AgentWorkspaceGate.AcquireAsync(workspace, cancellationToken).ConfigureAwait(false);
        var queueMilliseconds = queueTimer.Elapsed.TotalMilliseconds;
        var provider = AgentProfile.ResolveProvider(settings);
        var localResume = options?.LocalClaudeResume;
        if (localResume is not null)
        {
            if (provider != AgentProfile.Claude || settings.AgentMode != "exec" ||
                !ClaudeCode.LocalClaudeSessions.SamePath(localResume.Workspace, workspace))
                return new AgentRunResult(false, -1, "", CoreText.Get("LocalClaudeResumeUnavailable"));
            var availability = ClaudeCode.LocalClaudeSessions.Check(localResume);
            if (availability != ClaudeCode.LocalClaudeAvailability.Ready)
                return new AgentRunResult(false, -1, "", CoreText.Get(availability == ClaudeCode.LocalClaudeAvailability.InUse
                    ? "LocalClaudeResumeInUse" : "LocalClaudeResumeUnavailable"));
            // Only change the session target; use the same permission policy as a new manual run.
            settings = settings with { AgentArguments = $"--resume {localResume.Id:D}" };
        }
        var localQwen = options?.LocalQwenResume;
        if (localQwen is not null)
        {
            if (provider != AgentProfile.Qwen || settings.AgentMode != "exec" ||
                !LocalQwenSessions.SamePath(localQwen.Workspace, workspace))
                return new AgentRunResult(false, -1, "", CoreText.Get("LocalQwenResumeUnavailable"));
            var available = await new LocalQwenSessions().CheckAsync(settings, localQwen, cancellationToken).ConfigureAwait(false);
            if (available != ClaudeCode.LocalClaudeAvailability.Ready)
                return new AgentRunResult(false, -1, "", CoreText.Get(available == ClaudeCode.LocalClaudeAvailability.InUse
                    ? "LocalQwenResumeInUse" : "LocalQwenResumeUnavailable"));
            settings = settings with { AuthorizedCliSessionId = localQwen.Id.ToString("D") };
        }
        var result = AgentProfile.GetExecutionKind(provider) switch
        {
            AgentProfile.ExecutionKind.KimiAcp => await KimiAcpRunner.RunAsync(settings, workspace, prompt, options, progress, cancellationToken).ConfigureAwait(false),
            AgentProfile.ExecutionKind.MuseExec => await MuseExecRunner.RunAsync(settings, workspace, prompt, progress, cancellationToken).ConfigureAwait(false),
            AgentProfile.ExecutionKind.Process => await RunLockedAsync(settings, workspace, prompt, progress, activeTurnChanged, cancellationToken, guardQwenOutput: localQwen is not null).ConfigureAwait(false),
            _ => throw new InvalidOperationException("The configured execution adapter is not supported.")
        };
        if (localResume is not null && result.Success &&
            (result.Claude is not { HasResult: true } resumedClaude ||
             !Guid.TryParse(resumedClaude.SessionId, out var returnedId) || returnedId != localResume.Id))
            return new AgentRunResult(false, -1, "", CoreText.Get("LocalClaudeResumeMismatch"));

        if (localQwen is not null && result.Success &&
            !string.Equals(result.CliSession?.SessionId, localQwen.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            return new AgentRunResult(false, -1, "", CoreText.Get("LocalQwenResumeUnavailable"));

        return result with
        {
            Metrics = (result.Metrics ?? new AgentExecutionMetrics()) with
            {
                QueueMilliseconds = queueMilliseconds,
                TotalMilliseconds = totalTimer.Elapsed.TotalMilliseconds
            }
        };
    }

    private static async Task<AgentRunResult> RunLockedAsync(BridgeSettings settings, string workspace, string prompt,
        IProgress<AgentRunProgress>? progress, Action<IActiveAgentTurn?>? activeTurnChanged, CancellationToken cancellationToken,
        bool guardQwenOutput = false)
    {
        cancellationToken.ThrowIfCancellationRequested();

        AgentInvocation invocation;
        try { invocation = AgentProfile.BuildInvocation(settings); }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        { return new AgentRunResult(false, -1, "", ex.Message); }
        // RunCoreAsync has already validated CAB's workspace trust before reaching this point.
        // exec has an additional Git check that interactive Codex does not require. Skip only
        // that check for managed exec/resume calls; keep sandbox and approval arguments intact.
        if (invocation.Provider == AgentProfile.Codex && invocation.Arguments.FirstOrDefault() == "exec" &&
            !invocation.Arguments.Contains("--skip-git-repo-check", StringComparer.Ordinal))
            invocation = invocation with { Arguments = new[] { "exec", "--skip-git-repo-check" }.Concat(invocation.Arguments.Skip(1)).ToArray() };
        // Partial output is opt-in because older Claude CLI versions may not support this flag.
        if (invocation.Provider == AgentProfile.Claude && progress is not null)
            invocation = invocation with { Arguments = invocation.Arguments.Append("--include-partial-messages").ToArray() };
        NodeCliPackageResolver.Resolution? nodePackage;
        try { nodePackage = NodeCliPackageResolver.Resolve(invocation.Executable, invocation.Provider); }
        catch (InvalidOperationException ex) { return new AgentRunResult(false, -1, "", ex.Message); }
        string executable;
        try { executable = nodePackage?.Executable ?? CodexExecutableResolver.Resolve(invocation.Executable); }
        catch (InvalidOperationException ex) { return new AgentRunResult(false, -1, "", ex.Message); }

        if (invocation.Provider == AgentProfile.Claude && settings.AgentMode == "exec" &&
            ChatFollowUpPolicy.Normalize(settings.ChatFollowUpMode) == ChatFollowUpPolicy.Steer && activeTurnChanged is not null)
        {
            var streamed = await ClaudeCode.ClaudeStreamingRunner.TryRunAsync(invocation, executable, nodePackage?.EntryPoint,
                workspace, prompt, progress, activeTurnChanged, cancellationToken).ConfigureAwait(false);
            if (streamed is not null) return streamed;
        }
        var start = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workspace,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };
        // Gemini documents this per-process trust handoff for headless hosts. It does not
        // change tool approval modes or persist trust in the user's global CLI settings.
        if (invocation.Provider == AgentProfile.Gemini)
            start.Environment["GEMINI_CLI_TRUST_WORKSPACE"] = "true";
        if (nodePackage is not null) start.ArgumentList.Add(nodePackage.EntryPoint);
        foreach (var argument in invocation.Arguments) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var processStartTimer = Stopwatch.StartNew();
        try
        {
            if (!process.Start()) return new AgentRunResult(false, -1, "", "Agent process did not start.");
            try { IncomingAttachmentRecovery.TrackProcess(process); }
            catch
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                throw;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new AgentRunResult(false, -1, "", ex.Message);
        }
        var processStartMilliseconds = processStartTimer.Elapsed.TotalMilliseconds;

        // Window shutdown can end the UI process before an async catch resumes.
        // Kill synchronously when cancellation is requested so the child cannot outlive it.
        using var cancellationRegistration = cancellationToken.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });

        var structuredCli = AgentProfile.IsBasicCliProvider(invocation.Provider);
        var stdout = ReadBoundedAsync(process.StandardOutput, MaxCapturedCharacters,
            invocation.Provider == AgentProfile.Codex, invocation.Provider == AgentProfile.Claude, progress,
            structuredCli ? invocation.Provider : null,
            guardQwenOutput ? settings.AuthorizedCliSessionId : null);
        var stderr = ReadBoundedTextAsync(process.StandardError, MaxCapturedCharacters, structuredCli ? null : progress);
        try
        {
            try
            {
                await process.StandardInput.WriteAsync(prompt.AsMemory(), cancellationToken).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException("Agent execution was cancelled while writing the prompt.", ex, cancellationToken);
                // The child may exit before consuming all input; its exit status and output remain authoritative.
            }
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            try { await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); } catch (InvalidOperationException) { }
            throw;
        }

        var (output, codex, claude, cliSession, outputTruncated) = await stdout.ConfigureAwait(false);
        var error = await stderr.ConfigureAwait(false);
        // Structured providers can write prompts, paths and tool payloads to stderr.
        // Return only fixed diagnostic categories, never any raw diagnostic text.
        var validCliResult = cliSession is { HasResult: true, SessionId: not null, TurnFailed: false };
        if (structuredCli) error = cliSession?.FailureGuidance ?? StructuredCliDiagnostics.Error(invocation.Provider, error, process.ExitCode, validCliResult);
        var usage = codex?.Usage ?? claude?.Usage ?? cliSession?.Usage;
        // Antigravity does not name the model in its output; the selected model is the one it ran.
        if (invocation.Provider == AgentProfile.Antigravity && usage is { Model: null } && invocation.Model is not null)
            usage = usage with { Model = invocation.Model };
        var success = process.ExitCode == 0;
        var exitCode = process.ExitCode;
        if (success && invocation.Provider == AgentProfile.Claude && claude?.HasResult != true)
        {
            success = false;
            exitCode = -1;
            error = AppendError(error, "Claude Code exited successfully without a terminal result event.");
        }
        if (success && invocation.Provider == AgentProfile.Claude && claude?.TurnFailed == true)
        {
            success = false;
            exitCode = -1;
            error = AppendError(error, "Claude Code reported a failed result event.");
        }
        if (structuredCli && !validCliResult)
        {
            success = false;
            if (exitCode == 0) exitCode = -1;
        }
        if (structuredCli && cliSession?.SessionId is not null && settings.AuthorizedCliSessionId is { } expectedId &&
            !string.Equals(cliSession?.SessionId, expectedId, StringComparison.OrdinalIgnoreCase))
        {
            success = false;
            if (exitCode == 0) exitCode = -1;
            error = AppendError(error, "The CLI returned a different session UUID than the authorized conversation.");
            cliSession = cliSession is null ? null : cliSession with { SessionId = null, TurnFailed = true };
        }
        return new AgentRunResult(success, exitCode, output, error, codex, outputTruncated)
        {
            Claude = claude,
            CliSession = cliSession,
            Usage = usage,
            Metrics = new AgentExecutionMetrics { ProcessStartMilliseconds = processStartMilliseconds }
        };
    }

    private static string AppendError(string error, string message)
        => string.IsNullOrWhiteSpace(error) ? message : error + Environment.NewLine + message;

    private static async Task<(string Output, CodexOutput? Codex, ClaudeOutput? Claude, CliSessionOutput? CliSession, bool Truncated)> ReadBoundedAsync(
        StreamReader reader, int limit, bool parseCodex, bool parseClaude, IProgress<AgentRunProgress>? progress,
        string? structuredProvider = null, string? authorizedSessionId = null)
    {
        var builder = new StringBuilder(Math.Min(limit, 16_384));
        var buffer = new char[8192];
        var parseEvents = parseCodex || parseClaude || structuredProvider is not null;
        var line = parseEvents ? new StringBuilder(1024) : null;
        var codexParser = parseCodex ? new CodexOutputParser.Accumulator() : null;
        var claudeParser = parseClaude ? new ClaudeOutputParser.Accumulator() : null;
        using var cliParser = structuredProvider is null ? null : new CliSessionOutputParser.Accumulator(structuredProvider, authorizedSessionId);
        var progressParser = progress is not null && (parseCodex || parseClaude) ? new AgentRunProgressParser(parseCodex ? AgentProfile.Codex : AgentProfile.Claude) : null;
        var droppingLongLine = false;
        var truncated = false;
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read == 0) break;
            if (cliParser is null)
            {
                var keep = Math.Min(read, limit - builder.Length);
                if (keep > 0) builder.Append(buffer, 0, keep);
                if (keep < read) truncated = true;
            }

            if (!parseEvents)
            {
                if (progress is not null)
                    for (var offset = 0; offset < read; offset += AgentRunProgressParser.MaxTextCharacters)
                        SafeReport(progress, new("stdout", new string(buffer, offset, Math.Min(AgentRunProgressParser.MaxTextCharacters, read - offset))));
                continue;
            }
            for (var i = 0; i < read; i++)
            {
                var ch = buffer[i];
                if (ch == '\n')
                {
                    if (!droppingLongLine)
                    {
                        var text = line!.ToString();
                        if (cliParser is not null)
                            foreach (var update in cliParser.AddLine(text)) SafeReport(progress, update);
                        else ProcessEventLine(text, codexParser, claudeParser, progressParser, progress);
                    }
                    line!.Clear();
                    droppingLongLine = false;
                }
                else if (!droppingLongLine)
                {
                    if (line!.Length < (cliParser is null ? CodexOutputParser.MaxLineCharacters : CliSessionOutputParser.MaxLineCharacters)) line.Append(ch);
                    else { line.Clear(); droppingLongLine = true; cliParser?.Invalidate(); truncated = true; }
                }
            }
        }
        if (!droppingLongLine && line is { Length: > 0 })
        {
            var tail = line.ToString();
            if (cliParser is not null)
                foreach (var update in cliParser.AddLine(tail)) SafeReport(progress, update);
            else ProcessEventLine(tail, codexParser, claudeParser, progressParser, progress);
        }
        cliParser?.Complete();
        var cliSession = cliParser?.Snapshot();
        return (cliSession?.FinalMessage ?? builder.ToString(), codexParser?.Snapshot(), claudeParser?.Snapshot(), cliSession,
            truncated || cliParser?.Truncated == true);
    }

    // Parses the line once and shares the JsonElement with the accumulators and the progress parser.
    // Each consumer keeps its own limits, so results match the string-based AddLine/ParseLine paths.
    private static void ProcessEventLine(string text, CodexOutputParser.Accumulator? codexParser,
        ClaudeOutputParser.Accumulator? claudeParser, AgentRunProgressParser? progressParser,
        IProgress<AgentRunProgress>? progress)
    {
        var trimmed = text.Trim();
        // Progress requires text[0] == '{', so a line the accumulators skip yields no progress either.
        if (trimmed.Length == 0 || trimmed.Length > CodexOutputParser.MaxLineCharacters || trimmed[0] != '{') return;
        JsonDocument document;
        try { document = JsonDocument.Parse(trimmed, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException)
        {
            // Invalid JSON, or deeper than the progress limit: only the accumulators accept depth up to 64.
            codexParser?.AddLine(text);
            claudeParser?.AddLine(text);
            return;
        }
        using (document)
        {
            var root = document.RootElement;
            codexParser?.AddParsed(root);
            claudeParser?.AddParsed(root);
            if (progressParser is null || text.Length > AgentRunProgressParser.MaxLineCharacters || text[0] != '{') return;
            // Raw-line parsing only tolerates JSON whitespace after the value.
            foreach (var ch in text.AsSpan(trimmed.Length))
                if (ch is not (' ' or '\t' or '\r' or '\n')) return;
            foreach (var update in progressParser.ParseRoot(root)) SafeReport(progress, update);
        }
    }

    private static async Task<string> ReadBoundedTextAsync(StreamReader reader, int limit, IProgress<AgentRunProgress>? progress)
    {
        var builder = new StringBuilder(Math.Min(limit, 16_384));
        var buffer = new char[8192];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read == 0) break;
            var keep = Math.Min(read, limit - builder.Length);
            if (keep > 0) builder.Append(buffer, 0, keep);
            if (progress is not null)
                for (var offset = 0; offset < read; offset += AgentRunProgressParser.MaxTextCharacters)
                    SafeReport(progress, new("stderr", new string(buffer, offset, Math.Min(AgentRunProgressParser.MaxTextCharacters, read - offset))));
        }
        return builder.ToString();
    }

    private static void SafeReport(IProgress<AgentRunProgress>? progress, AgentRunProgress update)
    {
        try { progress?.Report(update); }
        catch { /* Progress observers are UI-facing and must not break process draining. */ }
    }
}

public static class AgentArgumentParser
{
    // Splits a command-line string into arguments without invoking a shell.
    public static IReadOnlyList<string> Parse(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return Array.Empty<string>();
        var args = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var started = false;
        for (var index = 0; index < commandLine.Length; index++)
        {
            var ch = commandLine[index];
            if (ch == '\\')
            {
                var slashStart = index;
                while (index + 1 < commandLine.Length && commandLine[index + 1] == '\\') index++;
                var slashCount = index - slashStart + 1;
                if (index + 1 < commandLine.Length && commandLine[index + 1] == '"')
                {
                    current.Append('\\', slashCount / 2);
                    if (slashCount % 2 == 1) current.Append('"');
                    else quoted = !quoted;
                    index++;
                    started = true;
                    continue;
                }
                current.Append('\\', slashCount);
                started = true;
                continue;
            }
            if (ch == '"') { quoted = !quoted; started = true; continue; }
            if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (started) { args.Add(current.ToString()); current.Clear(); started = false; }
                continue;
            }
            current.Append(ch);
            started = true;
        }
        if (quoted) throw new FormatException("Agent arguments contain an unterminated quote.");
        if (started) args.Add(current.ToString());
        return args;
    }
}

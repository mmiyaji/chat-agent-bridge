using ChatAgentBridge.Core.AppServer;

namespace ChatAgentBridge.Core.Sessions;

/// <summary>Persists App Server bindings using the same per-conversation lock as exec/detach.</summary>
public sealed class AppServerSessionRunner(SessionStore store, IAppServerRunner? runner = null)
{
    private readonly IAppServerRunner _runner = runner ?? new CodexAppServerRunner();

    public Task<AgentRunResult> RunAsync(SessionKey key, BridgeSettings settings, string prompt,
        AppServerRunOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(prompt);
        if (settings.AgentMode != "app-server") throw new ArgumentException("App Server mode is required.", nameof(settings));
        if (AgentProfile.ResolveProvider(settings) != AgentProfile.Codex)
            throw new InvalidOperationException("Codex App Server requires the Codex provider. Select Codex or detach the saved session before changing providers.");
        return store.WithSessionLockAsync(key, async token =>
        {
            settings = await store.ApplyWorkspaceAsync(key, settings, token).ConfigureAwait(false);
            var existing = await store.FindExecutionBindingAsync(key, token).ConfigureAwait(false);
            if (existing is { } attached && attached.HasLocalCodexProvenance() &&
                !SessionStore.IsLocalCodexChatBindingValid(attached, key, settings))
                return new AgentRunResult(false, -1, "", "The attached Codex session is no longer available in this chat.");
            prompt = await store.PrepareHandoffPromptAsync(key, prompt, token).ConfigureAwait(false);
            if (existing?.AgentPermissionMode is not null)
                settings = settings with { AgentPermissionMode = existing.AgentPermissionMode };
            var workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.WorkspaceRoot));
            if (!ExecutionPolicy.IsWorkspaceTrusted(settings, workspace))
                throw new InvalidOperationException("The selected workspace is outside the configured trusted workspace roots.");
            var executable = NormalizeExecutable(settings.AgentExecutable, workspace);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (existing is not null &&
                (existing.AgentArguments is not ("app-server" or SessionStore.LocalCodexMarker) ||
                !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(existing.WorkspaceRoot)), workspace, comparison) ||
                !string.Equals(existing.AgentExecutable, executable, comparison)))
                throw new InvalidOperationException("The saved session belongs to another mode, workspace, or executable. Detach it before changing settings.");

            if (options?.SessionId is not null && options.SessionId != existing?.SessionId)
                throw new ArgumentException("A session ID must come from the saved conversation binding.", nameof(options));
            if (options?.LocalCodexResume is not null)
                throw new ArgumentException("A local session must come from the saved conversation binding.", nameof(options));
            var localCodex = existing is { LocalCodexConfig: { } config }
                ? new LocalCodexSession(Guid.Parse(existing.SessionId), workspace, config, null, existing.UpdatedAt) : null;
            var effectiveOptions = (options ?? new AppServerRunOptions()) with
            { SessionId = existing?.SessionId, LocalCodexResume = localCodex };
            var effectiveEffort = existing?.ReasoningEffort ??
                (existing?.Model is null || string.Equals(AgentProfile.NormalizeModel(existing.Model), AgentProfile.NormalizeModel(settings.AgentModel), StringComparison.Ordinal)
                    ? AgentProfile.NormalizeReasoningEffort(settings.AgentReasoningEffort) : null);
            var run = await _runner.RunAsync(settings with { WorkspaceRoot = workspace, AgentModel = existing?.Model ?? settings.AgentModel,
                AgentReasoningEffort = effectiveEffort }, prompt, effectiveOptions, token).ConfigureAwait(false);
            if (!Guid.TryParse(run.SessionId, out var actualId) || actualId == Guid.Empty)
                return Fail(run.Result, "App Server did not return a valid session id.");
            if (existing is not null && Guid.Parse(existing.SessionId) != actualId)
                return Fail(run.Result, "App Server returned a different session id. The saved binding was retained.");

            // thread/start alone does not deliver the prompt. Preserve a pending switch
            // and its notes if turn/start was rejected or the returned workspace was wrong.
            if (!run.Result.Success && !run.PromptAccepted) return run.Result;

            await store.SaveAsync(new SessionBinding(key, workspace, executable, existing?.AgentArguments ?? "app-server", actualId.ToString("D"), DateTimeOffset.UtcNow,
                existing?.Model, existing?.ReasoningEffort, existing?.ChatApprovalMode, existing?.ChatResultMode,
                existing?.AgentPermissionMode, existing?.FirstApprovalFingerprint,
                FirstApprovalComponents: existing?.FirstApprovalComponents, LocalCodexConfig: existing?.LocalCodexConfig,
                LocalCodexConnection: existing?.LocalCodexConnection), CancellationToken.None).ConfigureAwait(false);
            return run.Result;
        }, cancellationToken);
    }

    private static string NormalizeExecutable(string executable, string workspace)
    {
        if (string.IsNullOrWhiteSpace(executable)) throw new ArgumentException("An agent executable is required.", nameof(executable));
        if (Path.IsPathFullyQualified(executable)) return Path.GetFullPath(executable);
        return executable.Contains(Path.DirectorySeparatorChar) || executable.Contains(Path.AltDirectorySeparatorChar)
            ? Path.GetFullPath(executable, workspace) : executable.Trim();
    }

    private static AgentRunResult Fail(AgentRunResult result, string error) => result with
    {
        Success = false, ExitCode = result.ExitCode == 0 ? -1 : result.ExitCode,
        Error = string.IsNullOrWhiteSpace(result.Error) ? error : result.Error + Environment.NewLine + error
    };
}

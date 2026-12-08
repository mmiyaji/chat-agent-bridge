using ChatAgentBridge.Core;
using ChatAgentBridge.Core.AppServer;
using ChatAgentBridge.Core.ClaudeCode;
using ChatAgentBridge_Desktop.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ChatAgentBridge_Desktop.ViewModels;

public partial class MainPageViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalClaudeResume))]
    [NotifyPropertyChangedFor(nameof(LocalClaudeResumeSummary))]
    public partial LocalClaudeSession? LocalClaudeResume { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalClaudeResume))]
    [NotifyPropertyChangedFor(nameof(LocalClaudeResumeSummary))]
    public partial LocalCodexSession? LocalCodexResume { get; set; }

    public bool ShowLocalClaudeResume => _settings is { } settings &&
        (settings.AgentMode, AgentProfile.ResolveProvider(settings)) is
            ("exec", AgentProfile.Claude) or ("app-server", AgentProfile.Codex);

    public bool CanSelectLocalClaudeResume => ShowLocalClaudeResume && CanRun();
    public bool HasLocalClaudeResume => LocalClaudeResume is not null || LocalCodexResume is not null;
    public string LocalClaudeResumeSummary => LocalClaudeResume is { } session
        ? ViewModelText.Get("LocalClaudeSelected", session.Title ?? session.Id.ToString("D")[..8])
        : LocalCodexResume is { } codex ? ViewModelText.Get("LocalCodexSelected", codex.Title ?? codex.Id.ToString("D")[..8]) : "";

    internal async Task<IReadOnlyList<LocalSessionChoice>> LoadLocalSessionChoicesAsync()
    {
        if (!CanSelectLocalClaudeResume || _settings is not { } settings) return [];
        var workspace = settings.WorkspaceRoot;
        if (!ExecutionPolicy.IsWorkspaceTrusted(settings, workspace)) return [];
        if (AgentProfile.ResolveProvider(settings) == AgentProfile.Codex)
        {
            return (await new LocalCodexSessions().ListTrustedAsync(settings))
                .Where(s => SameLocalClaudeWorkspace(workspace, s.Workspace)).Select(LocalSessionChoice.FromCodex).ToArray();
        }
        return await Task.Run(() => LocalClaudeSessions.List(workspace).Select(LocalSessionChoice.FromClaude).ToArray());
    }

    internal async Task<LocalClaudeAvailability> SelectLocalSessionResumeAsync(LocalSessionChoice choice)
    {
        if (!CanSelectLocalClaudeResume || _settings is not { } settings ||
            !SameLocalClaudeWorkspace(settings.WorkspaceRoot, choice.Workspace))
            return LocalClaudeAvailability.NotFound;
        var provider = AgentProfile.ResolveProvider(settings);
        var availability = choice switch
        {
            { Claude: { } claude } when provider == AgentProfile.Claude =>
                await Task.Run(() => LocalClaudeSessions.Check(claude)),
            { Codex: { } codex } when provider == AgentProfile.Codex =>
                (await new LocalCodexSessions().CheckAsync(settings, codex)) switch
                {
                    LocalCodexAvailability.Ready => LocalClaudeAvailability.Ready,
                    LocalCodexAvailability.InUse => LocalClaudeAvailability.InUse,
                    _ => LocalClaudeAvailability.NotFound
                },
            _ => LocalClaudeAvailability.NotFound
        };
        if (availability == LocalClaudeAvailability.Ready)
        {
            if (!CanSelectLocalClaudeResume || !ReferenceEquals(settings, _settings))
                return LocalClaudeAvailability.NotFound;
            LocalClaudeResume = choice.Claude;
            LocalCodexResume = choice.Codex;
        }
        return availability;
    }

    private static bool SameLocalClaudeWorkspace(string a, string b)
    {
        if (!Path.IsPathFullyQualified(a) || !Path.IsPathFullyQualified(b)) return false;
        return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshLocalClaudeResume()
    {
        LocalClaudeResume = null;
        LocalCodexResume = null;
        OnPropertyChanged(nameof(ShowLocalClaudeResume));
        OnPropertyChanged(nameof(CanSelectLocalClaudeResume));
    }
}

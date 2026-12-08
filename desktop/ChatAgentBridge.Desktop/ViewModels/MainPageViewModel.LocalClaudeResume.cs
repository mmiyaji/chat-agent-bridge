using ChatAgentBridge.Core;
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

    public bool ShowLocalClaudeResume => _settings is { AgentMode: "exec" } settings &&
        AgentProfile.ResolveProvider(settings) == AgentProfile.Claude;

    public bool CanSelectLocalClaudeResume => ShowLocalClaudeResume && CanRun();
    public bool HasLocalClaudeResume => LocalClaudeResume is not null;
    public string LocalClaudeResumeSummary => LocalClaudeResume is { } session
        ? ViewModelText.Get(session.AllowEdits ? "LocalClaudeSelectedEdits" : "LocalClaudeSelected", session.Title ?? session.Id.ToString("D")[..8])
        : "";

    internal async Task<IReadOnlyList<LocalClaudeSession>> LoadLocalClaudeSessionsAsync()
    {
        if (!CanSelectLocalClaudeResume || _settings is not { } settings) return [];
        var workspace = settings.WorkspaceRoot;
        if (!ExecutionPolicy.IsWorkspaceTrusted(settings, workspace)) return [];
        return await Task.Run(() => LocalClaudeSessions.List(workspace));
    }

    internal async Task<LocalClaudeAvailability> SelectLocalClaudeResumeAsync(LocalClaudeSession session)
    {
        if (!CanSelectLocalClaudeResume || _settings is not { } settings ||
            !SameLocalClaudeWorkspace(settings.WorkspaceRoot, session.Workspace))
            return LocalClaudeAvailability.NotFound;
        var availability = await Task.Run(() => LocalClaudeSessions.Check(session));
        if (availability == LocalClaudeAvailability.Ready)
        {
            if (!CanSelectLocalClaudeResume || !ReferenceEquals(settings, _settings))
                return LocalClaudeAvailability.NotFound;
            LocalClaudeResume = session;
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
        OnPropertyChanged(nameof(ShowLocalClaudeResume));
        OnPropertyChanged(nameof(CanSelectLocalClaudeResume));
    }
}

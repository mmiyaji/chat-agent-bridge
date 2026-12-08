
using System.Text.Json;
using ChatAgentBridge.Core.ClaudeCode;

namespace ChatAgentBridge.Core.Tests;

public sealed class LocalClaudeSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cab-local-claude-" + Guid.NewGuid().ToString("N"));
    private string Workspace => Path.Combine(_root, "project");
    private string OtherWorkspace => Path.Combine(_root, "other");
    private string Config => Path.Combine(_root, "claude");
    private string Registry => Path.Combine(Config, "sessions");

    public LocalClaudeSessionTests()
    {
        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(OtherWorkspace);
        Directory.CreateDirectory(Registry);
    }

    [Fact]
    public void ListsOnlyConfirmedSessionForExactWorkingDirectory()
    {
        var valid = Guid.NewGuid();
        WriteSession(valid, Workspace);
        WriteSession(Guid.NewGuid(), OtherWorkspace);
        WriteSession(Guid.NewGuid(), Workspace, Guid.NewGuid());
        var session = Assert.Single(LocalClaudeSessions.List(Workspace, Config));
        Assert.Equal(valid, session.Id);
        Assert.Equal(Workspace, session.Workspace);
        Assert.Equal("Test conversation", session.Title);
        Assert.Empty(LocalClaudeSessions.List(OtherWorkspace, Config));
    }

    [Fact]
    public void ListingDoesNotModifyTranscript()
    {
        var path = WriteSession(Guid.NewGuid(), Workspace);
        var before = File.ReadAllBytes(path);
        var stamp = File.GetLastWriteTimeUtc(path);
        _ = Assert.Single(LocalClaudeSessions.List(Workspace, Config));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void ConfirmedLiveRegistrationBlocksEvenWhenIdleAndAllowsAfterExit()
    {
        var id = Guid.NewGuid();
        WriteSession(id, Workspace);
        Register(42, id, "idle");
        var session = Assert.Single(LocalClaudeSessions.List(Workspace, Config));
        Assert.Equal(LocalClaudeAvailability.InUse, LocalClaudeSessions.Check(session, Config, pid => pid == 42));
        Assert.Equal(LocalClaudeAvailability.Ready, LocalClaudeSessions.Check(session, Config, _ => false));
    }

    [Fact]
    public void OtherRegisteredSessionDoesNotBlock()
    {
        WriteSession(Guid.NewGuid(), Workspace);
        Register(42, Guid.NewGuid(), "running");
        var session = Assert.Single(LocalClaudeSessions.List(Workspace, Config));
        Assert.Equal(LocalClaudeAvailability.Ready, LocalClaudeSessions.Check(session, Config, _ => true));
    }

    [Fact]
    public void BrokenOrMissingRegistryIsNotTreatedAsProofOfExit()
    {
        WriteSession(Guid.NewGuid(), Workspace);
        var session = Assert.Single(LocalClaudeSessions.List(Workspace, Config));
        File.WriteAllText(Path.Combine(Registry, "42.json"), "{");
        Assert.Equal(LocalClaudeAvailability.Unknown, LocalClaudeSessions.Check(session, Config, _ => true));
        File.Delete(Path.Combine(Registry, "42.json"));
        Directory.Delete(Registry);
        Assert.Equal(LocalClaudeAvailability.Unknown, LocalClaudeSessions.Check(session, Config, _ => false));
    }

    [Fact]
    public void ChangedProfileOrRemovedSessionCannotResume()
    {
        var path = WriteSession(Guid.NewGuid(), Workspace);
        var session = Assert.Single(LocalClaudeSessions.List(Workspace, Config));
        Assert.Equal(LocalClaudeAvailability.NotFound, LocalClaudeSessions.Check(session, OtherWorkspace, _ => false));
        File.Delete(path);
        Assert.Equal(LocalClaudeAvailability.NotFound, LocalClaudeSessions.Check(session, Config, _ => false));
    }

    private string WriteSession(Guid id, string cwd, Guid? storedId = null)
    {
        var projectKey = new string(Workspace.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());
        var folder = Directory.CreateDirectory(Path.Combine(Config, "projects", projectKey));
        var path = Path.Combine(folder.FullName, id.ToString("D") + ".jsonl");
        var sessionId = storedId ?? id;
        File.WriteAllLines(path,
        [
            JsonSerializer.Serialize(new { type = "custom-title", sessionId, customTitle = "Test conversation" }),
            JsonSerializer.Serialize(new { type = "user", sessionId, cwd, isSidechain = false })
        ]);
        return path;
    }

    private void Register(int pid, Guid sessionId, string status) => File.WriteAllText(Path.Combine(Registry, pid + ".json"),
        JsonSerializer.Serialize(new { pid, sessionId, cwd = Workspace, status }));

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

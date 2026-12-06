using ChatAgentBridge.Core.Updates;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ChatAgentBridge.Core.Deployment;

if (OperatingSystem.IsWindows() && args.Length == 2 && args[0] == "--validate-identity-bundle")
{
    try { PortableIdentityBundle.LoadValidated(args[1]); return 0; }
    catch { return 1; }
}
if (OperatingSystem.IsWindows() && args.Length == 4 && args[0] == "--configure-identity" && args[2] == "--nonce")
    return await PortableIdentitySetupRunner.RunAsync(args[1], args[3]);
if (!OperatingSystem.IsWindows() || args.Length != 4 || args[0] != "--apply" || args[2] != "--nonce") return 2;
PortableUpdatePlan? plan = null;
var parentHasExited = false;
using var workLeaseScope = new WorkLeaseScope();
var starter = new WindowsApplicationStarter();
try
{
    plan = await PortableUpdatePlan.ReadAsync(args[1]);
    if (plan.Nonce != args[3]) throw new InvalidDataException("Update nonce does not match.");
    workLeaseScope.Lease = PortableUpdateCacheCleanup.AcquireWorkLease(plan.WorkDirectory);
    await PortableUpdateApplier.ValidateStagingAsync(plan);
    var probe = Path.Combine(plan.InstallDirectory, ".cab-probe-" + plan.Nonce);
    using (File.Create(probe)) { }
    File.Delete(probe);
    // Verify and hold the original process before announcing readiness. The app cancels an uncommitted
    // update by terminating the helper; after it commits, even a slow shutdown must not abandon the update.
    using var parent = PortableUpdateParentWaiter.OpenExpectedParent(plan.ParentProcessId, plan.ParentStartTimeUtcTicks);
    await File.WriteAllTextAsync(plan.ReadyFile, plan.Nonce);
    await PortableUpdateParentWaiter.WaitForExitAsync(parent);
    parentHasExited = true;
    var result = await new PortableUpdateApplier(starter).ApplyAsync(plan);
    if (result.Success) CleanVerifiedPayload(plan);
    if (!result.Success) ShowFailure(plan, result.RolledBack);
    return result.Success ? 0 : 1;
}
catch (Exception error)
{
    if (plan is not null)
    {
        try
        {
            await File.WriteAllTextAsync(plan.ResultFile,
                JsonSerializer.Serialize(new PortableUpdateResult(false, false, plan.ReleaseVersion, error.GetType().Name)));
            if (parentHasExited && !starter.Restored)
                await starter.StartRestoredAsync(Path.Combine(plan.InstallDirectory, "ChatAgentBridge.Desktop.exe"), plan.DataDirectory, CancellationToken.None);
        }
        catch { /* Preserve the backup and plan for manual recovery. */ }
        if (parentHasExited) ShowFailure(plan, false);
    }
    return 1;
}

static void CleanVerifiedPayload(PortableUpdatePlan plan)
{
    try { PortableUpdateCacheCleanup.CleanSuccessfulPayload(plan); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
}

static void ShowFailure(PortableUpdatePlan plan, bool rolledBack)
{
    var japanese = plan.Language?.StartsWith("ja", StringComparison.OrdinalIgnoreCase) == true;
    var text = japanese
        ? (rolledBack ? "更新後の起動を確認できなかったため、以前の版に戻しました。" : "更新または復旧に失敗しました。ファイルが混在している可能性があるため、このフォルダーのアプリを起動しないでください。Dataと以下の更新結果・バックアップを削除せず、正規ZIPを別フォルダーに展開して復旧してください。")
        : (rolledBack ? "The update did not start successfully. The previous version has been restored." : "The update or recovery failed. Files may be mixed; do not run the app from this folder. Preserve Data and the update result and backup below. Extract an official ZIP to a separate folder to recover:");
    Native.MessageBoxW(0, text + "\n\n" + plan.WorkDirectory, "Chat Agent Bridge", 0x10);
}

sealed class WindowsApplicationStarter : IPortableApplicationStarter
{
    public bool Restored { get; private set; }

    public async Task<bool> StartAndConfirmAsync(string executable, string dataDirectory, string healthEventName, CancellationToken cancellationToken)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, healthEventName);
        var start = CreateStart(executable, dataDirectory);
        start.Environment["CAB_PORTABLE_UPDATE_READY_EVENT"] = healthEventName;
        start.Environment["CAB_PORTABLE_UPDATE_FULL_STARTUP"] = "1";
        using var process = Process.Start(start) ?? throw new IOException("The updated application did not start.");
        // Allow for service and window setup, then the separate migration and page startup budgets.
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(90) && !process.HasExited)
        {
            if (ready.WaitOne(0)) return true;
            await Task.Delay(100, cancellationToken);
        }
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }
        return false;
    }

    public Task StartRestoredAsync(string executable, string dataDirectory, CancellationToken cancellationToken)
    {
        using var process = Process.Start(CreateStart(executable, dataDirectory)) ?? throw new IOException("The previous application did not start.");
        Restored = true;
        return Task.CompletedTask;
    }

    private static ProcessStartInfo CreateStart(string executable, string dataDirectory)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
        start.ArgumentList.Add("--data-dir");
        start.ArgumentList.Add(dataDirectory);
        // A restored process must not inherit a stale startup event.
        start.Environment.Remove("CAB_PORTABLE_UPDATE_READY_EVENT");
        start.Environment.Remove("CAB_PORTABLE_UPDATE_FULL_STARTUP");
        return start;
    }
}

static class Native
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int MessageBoxW(nint owner, string text, string title, uint type);
}

sealed class WorkLeaseScope : IDisposable
{
    public FileStream? Lease { get; set; }
    public void Dispose() => Lease?.Dispose();
}

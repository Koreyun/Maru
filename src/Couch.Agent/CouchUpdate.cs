using System.Diagnostics;
using Couch.Core.Install;
using Couch.Core.IO;
using Couch.Core.Logging;

namespace Couch.Agent;

/// <summary>
/// Install and restart chosen on the TV (Couch.Core.Install.CouchAfterUpdate). The shell has already
/// run `update apply`, which downloaded the new version and said it waits for the desk. Here: mark
/// the way back, leave couch mode exactly as Exit to desk does, and run `update apply` again, now at
/// the desk; it quits this tray and Velopack starts the new one, which takes the mark and goes back to
/// the TV. If the update does not go ahead, the mark is cleared and this tray goes back to the TV.
/// Nothing new touches the screens or the TV: leaving and coming back are the usual Exit to desk and
/// TV mode.
/// </summary>
internal static class CouchUpdate
{
    private static int _running;

    /// <summary>How long `update apply` may take at the desk (the package is already downloaded).</summary>
    private static readonly TimeSpan ApplyLimit = TimeSpan.FromMinutes(5);

    /// <summary>After apply said yes, how long this tray waits to be told to quit before it takes the update as not started.</summary>
    private static readonly TimeSpan QuitWait = TimeSpan.FromSeconds(30);

    public static void Start(AgentHost host, string why)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            host.Log.Line($"update: {why}: one is already under way; ignored");
            return;
        }
        new Thread(() =>
        {
            try { Run(host, why); }
            catch (Exception ex) { host.Log.Warn($"update from the TV: failed: {ex.Message}"); }
            finally { Interlocked.Exchange(ref _running, 0); }
        }) { IsBackground = true, Name = "update from the TV" }.Start();
    }

    private static void Run(AgentHost host, string why)
    {
        var log = host.Log;
        if (!host.Live || host.DeskSimulation)
        {
            log.Line($"update: {why}: a dry run; would leave couch mode, apply the update and come back to the TV (nothing done)");
            return;
        }
        string? agent = Environment.ProcessPath;
        if (agent is null) { log.Warn($"update: {why}: this program's path is not known; nothing done"); return; }

        var files = new PhysicalFileSystem();
        string folder = host.Files.Directory;
        var before = host.State.Load();
        log.Line($"update: {why}: before: {(before.Couch ? "couch" : before.Entering ? "entering" : "desk")}; leaving couch mode to apply it, then back to the TV ({CouchAfterUpdate.PathIn(folder)})");
        CouchAfterUpdate.Mark(files, folder, DateTime.UtcNow);

        host.Session.StartRun();
        host.Session.Leave(closeFrontend: true);
        var after = host.State.Load();
        if (after.Couch || after.Entering)
        {
            CouchAfterUpdate.Clear(files, folder);
            log.Warn("update: couch mode did not end, so the update is not applied (it waits for the desk as before)");
            return;
        }
        log.Line("update: at the desk; applying");

        var start = new ProcessStartInfo(agent) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
        start.ArgumentList.Add("update");
        start.ArgumentList.Add("apply");
        int code;
        using (var p = Process.Start(start))
        {
            if (p is null) { BackToTv(host, files, folder, "maru-agent update apply did not start"); return; }
            if (!p.WaitForExit(ApplyLimit))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                BackToTv(host, files, folder, $"maru-agent update apply took longer than {ApplyLimit.TotalMinutes:0} min");
                return;
            }
            code = p.ExitCode;
        }
        // 0: the updater waits for maru-agent to exit and this tray has been told to quit (its log
        // says so). Anything else: not applied (its own log line says why).
        if (code != 0) { BackToTv(host, files, folder, $"maru-agent update apply ended with code {code} (see its log line above)"); return; }
        log.Line("update: the updater has it; this tray quits and the new version comes back to the TV");
        Thread.Sleep(QuitWait);
        BackToTv(host, files, folder, $"this tray was still running {QuitWait.TotalSeconds:0} s after the update was started");
    }

    private static void BackToTv(AgentHost host, IFileSystem files, string folder, string why)
    {
        CouchAfterUpdate.Clear(files, folder);
        host.Log.Warn($"update: not applied: {why}; back to the TV");
        if (Tray.Current is { } tray) tray.BackToTv("update: not applied, back to the TV");
        else host.Log.Line("update: no tray to go back to the TV with; pick up the controller");
    }
}

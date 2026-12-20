using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Install;

/// <summary>
/// The update engine as the flow sees it: Velopack's UpdateManager in maru-agent, a fake in tests.
/// Every call may contact the feed; none of them touches Couch's data folder.
/// </summary>
public interface IUpdater
{
    /// <summary>Installed (or an unzipped portable copy) rather than run from a build folder.</summary>
    bool IsInstalled { get; }

    /// <summary>The running version, or "" when not installed.</summary>
    string CurrentVersion { get; }

    /// <summary>The Velopack install folder.</summary>
    string InstallRoot { get; }

    /// <summary>A newer version already downloaded and waiting to be applied, or null.</summary>
    string? PendingVersion { get; }

    /// <summary>Asks the feed; the newer version, or null when up to date.</summary>
    string? Check();

    /// <summary>Downloads the version the last Check found (packages\ inside the install folder).</summary>
    void Download(Action<int> progress);

    /// <summary>The size of the full package the last Check found, or null when not known.</summary>
    long? DownloadBytes => null;

    /// <summary>The free space on the drive of the install folder, or null when not known.</summary>
    long? FreeBytes => null;

    /// <summary>
    /// Starts the updater, which waits for this process to exit, swaps the version in and starts
    /// maru-agent again with restartArgs (or not at all when null). The caller then exits.
    /// </summary>
    void ApplyAfterExit(string[]? restartArgs);
}

/// <summary>
/// check, download and apply, each through UpdateRules first. Every step logs the state before,
/// what was done and the state after, and returns an UpdateReport for the screen.
/// inCouchSession reads state.json; before applying, the running agent is also asked
/// (<c>agent</c>: IpcQuery in maru-agent), and either one saying couch mode is on is enough to
/// refuse. The agent's answer also says how to start the tray again afterwards.
/// </summary>
/// <param name="stopTray">
/// Asked just before the updater starts, only when an agent is running: asks it to quit and waits
/// (maru-agent: a named signal, then the install's other maru-agent processes gone), and says what
/// happened. Velopack's updater cannot wait for this process (it is refused the handle) and kills
/// whatever still runs from the install folder, so the tray quits cleanly first instead.
/// </param>
/// <param name="startTray">Starts the tray again with these arguments when it was stopped for an updater that then did not start.</param>
public sealed class UpdateFlow(IUpdater updater, UpdateFeed feed, Func<bool> inCouchSession, string dataDirectory, ILogger log, Func<string>? stopTray = null,
    Action<IReadOnlyList<string>>? startTray = null)
{
    /// <param name="agent">Asked only when applying: the running agent, or null when none is running.</param>
    /// <param name="reopen">The window the update was started from, opened again afterwards.</param>
    public UpdateReport Run(UpdateStep step, Func<RunningAgent?>? agent = null, ReopenAfterUpdate reopen = ReopenAfterUpdate.None)
    {
        string current = updater.IsInstalled ? updater.CurrentVersion : "";
        var early = UpdateRules.Decide(UpdateStep.Check, Facts(null));
        if (!early.Allowed)
        {
            log.Line($"update {Name(step)}: not done: {early.Reason}");
            return new(feed.CanCheck ? UpdateState.NotInstalled : UpdateState.Off, current, null, early.Reason);
        }

        IReadOnlyList<string>? stopped = null; // the tray's arguments, once it was asked to quit
        try
        {
            string? pending = updater.PendingVersion;
            log.Line($"update {Name(step)}: before: installed {current}, downloaded {pending ?? "none"}, source {feed.Reason} {feed.Location}, install folder {updater.InstallRoot}");
            string? available;
            try
            {
                available = updater.Check();
                log.Line($"update check: feed offers {available ?? "nothing newer"}");
            }
            catch (Exception ex) when (step is UpdateStep.Check or UpdateStep.Download && pending is not null)
            {
                // Said, with the downloaded one still offered: a screen shows "Install and restart"
                // only after a check, so a failed check alone kept it out of reach without internet.
                log.Warn($"update check: the feed could not be read ({ex.Message}); {pending} is downloaded and can be installed");
                return Report(pending, pending, $"The internet could not be reached to look for a newer version. {Couch.Core.Brand.AppName} {pending} is downloaded and ready to install.");
            }
            catch (Exception ex) when (step == UpdateStep.Apply && pending is not null)
            {
                // Already downloaded: installing it needs no internet.
                available = null;
                log.Warn($"update check: the feed could not be read ({ex.Message}); installing the downloaded {pending}");
            }
            // A download from an earlier run counts even if the feed has since gone quiet.
            available ??= pending;
            if (step == UpdateStep.Check || available is null)
                return Report(available, pending, available is null ? $"{Couch.Core.Brand.AppName} {current} is up to date." : $"{Couch.Core.Brand.AppName} {available} is available.");

            if (pending != available)
            {
                var download = UpdateRules.Decide(UpdateStep.Download, Facts(available) with { Downloaded = false });
                if (!download.Allowed)
                {
                    log.Line("update download: not done: " + download.Reason);
                    return new(UpdateState.Failed, current, available, download.Reason);
                }
                // Room first (UpdateRules.Room): a full disk would fail the download half-way.
                var room = UpdateRules.Room(updater.DownloadBytes, updater.FreeBytes, updater.InstallRoot);
                log.Line($"update download: room: package {Size(updater.DownloadBytes)}, free {Size(updater.FreeBytes)}: {(room.Allowed ? "enough" : "not enough")}");
                if (!room.Allowed)
                {
                    log.Line("update download: not done: " + room.Reason);
                    return new(UpdateState.Failed, current, available, room.Reason);
                }
                int last = -1;
                updater.Download(p => { if (p / 25 != last / 25) { last = p; log.Line($"update download: {p}%"); } });
                pending = updater.PendingVersion ?? available;
                log.Line($"update download: after: downloaded {pending}");
            }
            if (step == UpdateStep.Download)
                return Report(available, pending, $"{Couch.Core.Brand.AppName} {available} is downloaded. Choose Install and restart at the desk to finish.");

            var running = agent?.Invoke();
            bool fromState = inCouchSession(), fromAgent = running?.InCouch == true;
            bool session = fromState || fromAgent;
            log.Line($"update apply: couch session: state file {(fromState ? "on" : "off")}, running agent {(running is null ? "none" : fromAgent ? "on" : "off")}");
            var apply = UpdateRules.Decide(UpdateStep.Apply, Facts(available) with { Downloaded = true, InCouchSession = session });
            if (!apply.Allowed)
            {
                log.Line("update apply: not done: " + apply.Reason);
                return new(session ? UpdateState.WaitingForDesk : UpdateState.Failed, current, available, apply.Reason);
            }
            var args = UpdateRules.RestartArgs(running, reopen);
            log.Line($"update apply: starting the updater for {available}; agent running: {(running is null ? "no" : "started with [" + string.Join(' ', running.Args ?? ["?"]) + "]")}; reopen: {reopen}; restart: {(args is null ? "no" : "maru-agent " + string.Join(' ', args))}; data folder {dataDirectory} is not part of the install and is left alone");
            if (running is not null && stopTray is not null) stopped = UpdateRules.TrayArgs(running);
            if (running is not null && stopTray is not null) log.Line("update apply: the running agent: " + stopTray());
            updater.ApplyAfterExit(args);
            log.Line("update apply: after: the updater is waiting for maru-agent to exit");
            return new(UpdateState.Applying, current, available, $"Installing {Couch.Core.Brand.AppName} {available}. {Couch.Core.Brand.AppName} closes now and comes back on the new version.");
        }
        catch (Exception ex)
        {
            log.Warn($"update {Name(step)}: failed: {ex.Message}");
            if (stopped is not null && startTray is not null)
            {
                // The tray quit for an updater that never ran (removed or blocked): without this Maru,
                // its controller start included, was gone until someone started it by hand.
                log.Line("update apply: starting the tray again as it was");
                try { startTray(stopped); }
                catch (Exception again) { log.Warn($"update apply: the tray could not be started again: {again.Message}"); }
            }
            return new(UpdateState.Failed, current, null, "The update did not work. " + Support.PlainWords.Why(ex));
        }

        UpdateReport Report(string? available, string? pending, string message) => new(
            available is null ? UpdateState.UpToDate : pending == available ? UpdateState.Downloaded : UpdateState.Available,
            current, available, message);
    }

    private UpdateFacts Facts(string? available) =>
        new(feed, updater.IsInstalled, false, available, false, updater.IsInstalled ? updater.InstallRoot : "", dataDirectory);

    private static string Name(UpdateStep s) => s.ToString().ToLowerInvariant();

    private static string Size(long? bytes) => bytes is { } b ? $"{b / 1048576.0:0} MB" : "not known";
}

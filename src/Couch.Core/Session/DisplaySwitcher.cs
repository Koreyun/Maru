using System.Globalization;
using Couch.Core.Displays;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Core.Session;

/// <summary>
/// Moves the picture to the TV and back. A line-by-line port of Set-CouchDisplay,
/// Restore-DeskDisplay and the snapshot functions in prototype/CouchMode.ps1, including the
/// step-by-step fallbacks (MultiMonitorTool in the script, Windows' own display settings now:
/// IDisplaySteps), the "trusted" checks and every log line. See docs/LESSONS.md:
/// the one-step capture/restore is the path that works; the rest is the fallback.
/// </summary>
public sealed class DisplaySwitcher(
    CouchSettings settings,
    IDisplays displays,
    IDisplaySteps steps,
    IFileSystem files,
    SessionFiles paths,
    IClock clock,
    ILogger log)
{
    private static readonly Dictionary<string, uint> Topo = new(StringComparer.OrdinalIgnoreCase)
    {
        ["internal"] = 1, ["clone"] = 2, ["extend"] = 4, ["external"] = 8,
    };

    private string Tv => settings.TvMonitorId;
    private string[] Desk => settings.DeskMonitorIds;

    /// <summary>Somebody wants the desk instead: a wait for a slow TV ends (TvWaitSeconds).</summary>
    public Func<bool> GiveUp { get; init; } = () => false;

    /// <summary>The wait for a slow TV begins (TvWaitSeconds), so the loading screen can say so.</summary>
    public Action? WaitsForTv { get; init; }

    /// <summary>When a TV that has not come on is given up on; the shortest waits still apply (TvWaitSeconds).</summary>
    private DateTime _tvBy;
    private bool _toldWaiting;

    /// <summary>There is time left for a slow TV. Says so once, in the log and to WaitsForTv.</summary>
    private bool TvMayStillCome()
    {
        if (settings.TvWaitSeconds <= 0 || clock.UtcNow >= _tvBy) return false;
        if (GiveUp()) { log.Line("display: the desk was asked for; no longer waiting for the TV"); _tvBy = clock.UtcNow; return false; }
        if (!_toldWaiting)
        {
            _toldWaiting = true;
            log.Line($"display: the TV is not there yet; waiting up to {(_tvBy - clock.UtcNow).TotalSeconds:0} s more (TvWaitSeconds)");
            WaitsForTv?.Invoke();
        }
        return true;
    }

    // ---- reading ----

    private DisplayReport Report()
    {
        try { return displays.Read(); }
        catch { return new DisplayReport([], 0); }
    }

    private bool Trusted() => Report().Trusted;
    private bool Active(string id) => Report().IsActive(id);
    private bool Primary(string id) => Report().IsPrimary(id);
    private string OutputFor(string id) => Report().OutputFor(id);
    private bool DeskActive(bool all) => Report().DeskActive(Desk, all);

    public void WriteState(string label) => log.Line(Report().StateLine(label));

    /// <summary>Wait-Display: polls every 250 ms until the condition holds or time runs out.</summary>
    private bool WaitDisplay(Func<bool> condition, int seconds)
    {
        var deadline = clock.UtcNow.AddSeconds(seconds);
        while (clock.UtcNow < deadline)
        {
            if (condition()) return true;
            clock.Sleep(TimeSpan.FromMilliseconds(250));
        }
        return condition();
    }

    // ---- step by step (MultiMonitorTool's commands, done natively) ----

    private bool Mmt(string action, string file)
    {
        if (!steps.Available) { log.Line($"display: step-by-step switching is not available ({steps.Name})"); return false; }
        steps.Run($"/{action} \"{file}\"");
        return true;
    }

    private bool MmtCmd(string arguments)
    {
        if (!steps.Available) { log.Line($"display: step-by-step switching is not available ({steps.Name})"); return false; }
        steps.Run(arguments);
        clock.Sleep(TimeSpan.FromMilliseconds(400));
        return true;
    }

    /// <summary>
    /// Invoke-MmtUntil: always runs the command. If the screen report can be relied on, waits
    /// until Windows shows the change (retrying once); otherwise waits a fixed time.
    /// </summary>
    private bool MmtUntil(string arguments, Func<bool> condition, int seconds, string what, int blindDelayMs = 1500)
    {
        bool trusted = Trusted();
        if (!MmtCmd(arguments)) return false;
        if (!trusted) { clock.Sleep(TimeSpan.FromMilliseconds(blindDelayMs)); return true; }
        if (WaitDisplay(condition, seconds)) return true;
        if (!Trusted()) return true;
        log.Line($"display: '{what}' not confirmed, trying once more");
        MmtCmd(arguments);
        if (WaitDisplay(condition, seconds)) return true;
        log.Line($"display: '{what}' still not confirmed");
        return false;
    }

    // ---- one-step snapshots ----

    // The desk screens that were on when the arrangement was captured: the way back waits for these.
    // One switched off or unplugged before the sofa never comes on again, and waiting for it took
    // 16 s and the step-by-step way back. Null (not known, as after the agent started again): all.
    private string[]? _deskOn;

    private bool DeskBack() => Report().DeskActive(_deskOn ?? Desk, true);

    public void SaveDeskSnapshot()
    {
        try
        {
            var report = Report();
            var bytes = displays.Snapshot();
            if (bytes is { Length: > 0 })
            {
                files.WriteAllBytes(paths.DeskSnapshot, bytes);
                _deskOn = report.Trusted && Desk.Where(report.IsActive).ToArray() is { Length: > 0 } on ? on : null;
                if (_deskOn is { } some && some.Length < Desk.Length)
                    log.Line($"display: of the desk's screens only {string.Join(", ", some)} is on now; the way back waits for no other");
                log.Line($"display: desk arrangement captured ({bytes.Length} bytes)");
            }
            else log.Line("display: could not capture the desk arrangement");
        }
        catch (Exception ex) { log.Line("display: capture failed: " + ex.Message); }
    }

    /// <summary>True only if Windows then shows the monitors on and (unless it belongs to the desk) the TV off.</summary>
    public bool RestoreDeskSnapshot()
    {
        if (!files.FileExists(paths.DeskSnapshot)) { log.Line("display: no captured desk arrangement yet"); return false; }
        try
        {
            int r = displays.Restore(files.ReadAllBytes(paths.DeskSnapshot));
            log.Line($"display: restoring captured desk arrangement -> result {r} (0 = ok)");
            if (r != 0) return false;
            if (!Trusted()) clock.Sleep(TimeSpan.FromMilliseconds(3000));
            return WaitDisplay(() => DeskBack() && (settings.TvInDeskLayout || !Active(Tv)), 8);
        }
        catch (Exception ex) { log.Line("display: restore failed: " + ex.Message); return false; }
    }

    public void SaveTvSnapshot()
    {
        try
        {
            var bytes = displays.Snapshot();
            if (bytes is { Length: > 0 })
            {
                files.WriteAllBytes(paths.TvSnapshot, bytes);
                files.WriteAllText(paths.TvSnapshotBoot, clock.BootTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
                log.Line($"display: TV-only arrangement captured ({bytes.Length} bytes)");
            }
        }
        catch (Exception ex) { log.Line("display: TV-only capture failed: " + ex.Message); }
    }

    /// <summary>
    /// A capture is valid only until the next restart. The boot time is worked out
    /// from the uptime, so it wobbles a little; within 120 s counts as the same boot.
    /// </summary>
    public static bool SameBoot(DateTime savedBootUtc, DateTime currentBootUtc) =>
        Math.Abs((savedBootUtc - currentBootUtc).TotalSeconds) <= 120;

    /// <summary>True only if Windows then shows the TV as the main display and the desk monitors off.</summary>
    public bool RestoreTvSnapshot()
    {
        if (!files.FileExists(paths.TvSnapshot) || !files.FileExists(paths.TvSnapshotBoot)) return false;
        if (!Trusted()) return false;
        try
        {
            var saved = new DateTime(long.Parse(files.ReadAllText(paths.TvSnapshotBoot).Trim(), CultureInfo.InvariantCulture), DateTimeKind.Utc);
            if (!SameBoot(saved, clock.BootTimeUtc))
            {
                log.Line("display: TV-only capture is from before a restart; using the step-by-step switch this time");
                return false;
            }
            var bytes = files.ReadAllBytes(paths.TvSnapshot);
            int r = -1, tries = 0;
            // The TV may still be waking up; give it a few seconds to be seen on the HDMI cable.
            while (tries < 6 || TvMayStillCome())
            {
                tries++;
                r = displays.Restore(bytes);
                if (r == 0) break;
                clock.Sleep(TimeSpan.FromMilliseconds(1000));
            }
            log.Line($"display: one-step switch to the TV -> result {r} after {tries} tries (0 = ok)");
            _refused = r != 0;
            if (r != 0) return false;
            return WaitDisplay(() => Primary(Tv) && !DeskActive(false), 6);
        }
        catch (Exception ex) { log.Line("display: one-step switch failed: " + ex.Message); return false; }
    }

    // ---- the two directions ----

    /// <summary>
    /// The last <see cref="SetCouchDisplay"/> was certain the TV is not there (Windows' report,
    /// which can be relied on, never showed it on) and left the desk's screens as they were.
    /// </summary>
    public bool TvMissing { get; private set; }

    /// <summary>Windows gave an error for every try at the TV-only arrangement in this <see cref="SetCouchDisplay"/>.</summary>
    private bool _refused;

    /// <summary>
    /// Windows refused the TV and now lists no screen in use at all. That report is never "trusted"
    /// (nothing is on, yet Windows still counts the desk's screens), so the step-by-step way went on
    /// blind and couch mode opened with every screen dark (2026-12-29, result 31).
    /// </summary>
    private bool RefusedAndDark() => _refused && !WaitDisplay(() => Report().ActiveCount > 0, 2);

    public void SetCouchDisplay(CouchState s)
    {
        TvMissing = false;
        _refused = false;
        _tvBy = clock.UtcNow.AddSeconds(settings.TvWaitSeconds);
        _toldWaiting = false;
        string mode = settings.CouchDisplay;
        if (Is(mode, "none")) return;
        if (Is(mode, "tv"))
        {
            WriteState("before couch");
            // Remember the desk layout - unless the TV is definitely on when it should not be (a
            // leftover from a failed hand-back; saving that would make it permanent).
            // With nothing saved yet there is nothing to keep: the arrangement with the TV on is the
            // only way back to the desk's monitors (RestoreDeskDisplay switches the TV off after it).
            bool nothingSaved = !files.FileExists(paths.DeskSnapshot) && !files.FileExists(paths.DeskLayout);
            if (settings.TvInDeskLayout || !Trusted() || !Active(Tv) || nothingSaved)
            {
                if (!settings.TvInDeskLayout && Trusted() && Active(Tv))
                    log.Line("display: TV was already on and no desk layout was saved before; saving this one");
                SaveDeskSnapshot();
                if (!Mmt("SaveConfig", paths.DeskLayout)) return;
            }
            else
            {
                log.Line("display: TV was already on; keeping the previously saved desk layout");
            }

            // Fast path: the exact TV-only arrangement captured earlier in this Windows session.
            if (RestoreTvSnapshot())
            {
                WriteState("couch");
                return;
            }

            MmtUntil($"/enable {Tv}", () => Active(Tv), 6, "TV on");
            if (RefusedAndDark())
            {
                log.Line("display: Windows refused the TV and no screen is on; the TV counts as missing");
                WriteState("couch (refused)");
                TvMissing = displays is not DryRun.Displays;
                return;
            }
            if (Trusted() && !Active(Tv) && files.FileExists(paths.TvOnlyLayout))
            {
                log.Line("display: loading the saved TV-only layout instead");
                Mmt("LoadConfig", paths.TvOnlyLayout);
                WaitDisplay(() => Active(Tv), 8);
            }
            while (Trusted() && !Active(Tv) && TvMayStillCome())
            {
                clock.Sleep(TimeSpan.FromSeconds(1));
                MmtCmd($"/enable {Tv}");
                if (WaitDisplay(() => Active(Tv), 2)) log.Line("display: the TV came on");
            }
            if (Trusted() && !Active(Tv))
            {
                // Certain the TV is not available: do not switch the monitors off.
                log.Line("display: the TV did not come on as a display; leaving the screens as they are");
                WriteState("couch (not switched)");
                // A dry run never switched anything, so the TV not showing proves nothing.
                TvMissing = displays is not DryRun.Displays;
                return;
            }
            MmtUntil($"/SetPrimary {Tv}", () => Primary(Tv), 4, "TV as main display");
            MmtUntil("/disable " + string.Join(' ', Desk), () => !DeskActive(false), 4, "desk monitors off");
            WriteState("couch");
            if (Trusted() && Primary(Tv) && !DeskActive(false))
            {
                // Confirmed TV-only: capture it, so the next entry can switch in one step.
                SaveTvSnapshot();
                Mmt("SaveConfig", paths.TvOnlyLayout);
            }
            return;
        }
        if (Is(mode, "layout"))
        {
            if (!files.FileExists(paths.CouchLayout))
            {
                log.Line("display: no couch layout saved yet (run maru-agent save-couch-layout); left alone");
                return;
            }
            if (Mmt("SaveConfig", paths.DeskLayout))
            {
                Mmt("LoadConfig", paths.CouchLayout);
                log.Line("display: desk layout saved, couch layout loaded");
            }
            return;
        }
        if (!Topo.TryGetValue(mode, out uint preset))
        {
            log.Line($"display: unknown CouchDisplay '{mode}'; left alone");
            return;
        }
        s.SavedTopology = (int)displays.CurrentTopology();
        int r = displays.SetTopology(preset);
        log.Line($"display: saved preset {s.SavedTopology}, switched to '{mode}' (result {r}, 0 = ok)");
    }

    public void RestoreDeskDisplay(CouchState s)
    {
        string mode = settings.CouchDisplay;
        if (Is(mode, "none")) return;
        if (Is(mode, "tv"))
        {
            WriteState("before desk");
            // First choice: put back the exact arrangement Windows had before couch mode, in one step.
            if (RestoreDeskSnapshot())
            {
                WriteState("desk");
                return;
            }
            log.Line("display: falling back to the saved desk layout, step by step");
            string main = Desk.Length > 0 ? Desk[0] : "";
            if (files.FileExists(paths.DeskLayout))
            {
                Mmt("LoadConfig", paths.DeskLayout);
                if (Trusted()) WaitDisplay(DeskBack, 8);
                else clock.Sleep(TimeSpan.FromMilliseconds(4000));
            }
            else log.Line("display: no saved desk layout to load");

            if (Trusted() && !settings.TvInDeskLayout && Active(Tv))
            {
                // Address the screens by their Windows output names (\\.\DISPLAYn). Monitor IDs are
                // ambiguous on this PC because every output also lists the TV.
                string mainDev = OutputFor(main);
                string tvDev = OutputFor(Tv);
                log.Line($"display: TV still on; main monitor is on {mainDev}, TV on {tvDev}");
                if (mainDev.Length > 0 && tvDev.Length > 0)
                {
                    if (Primary(Tv))
                        MmtUntil($"/SetPrimary {mainDev}", () => Primary(main), 4, "desk monitor as main display");
                    MmtUntil($"/disable {tvDev}", () => !Active(Tv), 4, "TV off");
                }
            }
            else if (!Trusted() && !settings.TvInDeskLayout)
            {
                MmtCmd($"/disable {Tv}");
            }
            WriteState("desk");
            return;
        }
        if (Is(mode, "layout"))
        {
            if (files.FileExists(paths.DeskLayout))
            {
                if (Mmt("LoadConfig", paths.DeskLayout)) log.Line("display: desk layout restored");
            }
            else log.Line("display: no saved desk layout to restore");
            return;
        }
        uint t = (uint)s.SavedTopology;
        if (t is not (1 or 2 or 4 or 8)) t = Topo.GetValueOrDefault(settings.DeskDisplayFallback, 4u);
        int r = displays.SetTopology(t);
        log.Line($"display: restored preset {t} (result {r}, 0 = ok)");
    }

    /// <summary>
    /// After a hand-back: Windows' report, which can be relied on, shows none of the desk monitors
    /// on (the TV is still the only screen). Only then is the desk certainly not back; an untrusted
    /// report, or a mode other than "tv", never says so. Logged with the state when it is.
    /// Without this check, Leave said desk while the TV was the only screen, and the next start's
    /// recovery then saw nothing to put back.
    /// </summary>
    public bool DeskCertainlyMissing()
    {
        // A dry run never switched anything back.
        if (!Is(settings.CouchDisplay, "tv") || Desk.Length == 0 || displays is DryRun.Displays) return false;
        var report = Report();
        if (!report.Trusted || report.DeskActive(Desk, false)) return false;
        log.Line(report.StateLine("desk not back"));
        return true;
    }

    /// <summary>SaveCouchLayout mode: remember the current layout as the couch layout.</summary>
    public bool SaveCouchLayout() => Mmt("SaveConfig", paths.CouchLayout);

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Leaving couch mode put the desk back without an error, yet no desk monitor is on (KeepCouchWhenDeskNotBack).</summary>
public sealed class DeskNotBackException(string message) : Exception(message);

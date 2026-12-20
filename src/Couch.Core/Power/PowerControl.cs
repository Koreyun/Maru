using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Core.Power;

/// <summary>What the power menu and the sleep timer ask the agent for.</summary>
public enum PowerAction
{
    Sleep,
    ShutDown,
    Restart,
    /// <summary>Only the TV on again and showing the PC (the controller after a TV off); couch mode and the PC stay as they are.</summary>
    TvOn,
    /// <summary>Only the TV off (the TV driver's sleep command); couch mode and the PC stay as they are.</summary>
    TvOff,
    /// <summary>The sleep timer: leave couch mode (the desk back), the TV off, then SleepTimerOffAction.</summary>
    EverythingOff,
}

public static class PowerActions
{
    /// <summary>The name on the pipe (PowerRequest.Action) and in the log.</summary>
    public static string Name(PowerAction a) => a switch
    {
        PowerAction.Sleep => "sleep",
        PowerAction.ShutDown => "shutdown",
        PowerAction.Restart => "restart",
        PowerAction.TvOff => "tv-off",
        PowerAction.TvOn => "tv-on",
        _ => "everything-off",
    };

    public static PowerAction? Parse(string? name) =>
        Enum.GetValues<PowerAction>().Cast<PowerAction?>().FirstOrDefault(a => string.Equals(Name(a!.Value), name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>How a power action went, in one line for the log (and the reason when it stopped).</summary>
public sealed record PowerOutcome(bool Ok, string Line);

/// <summary>
/// The power menu and the sleep timer, in the agent. The desk
/// is ALWAYS put back before the PC sleeps, shuts down or restarts (CouchSession.Leave: screens,
/// windows, sound, HDR, animations, notifications and update hours), so it is right on wake; when
/// the desk cannot be put back the PC stays on. The TV off and the PC's power go through the
/// session's ports, so a dry run (or the desk simulation) only logs "would ...". Every step is
/// logged before, as it acts, and after. One action at a time: a second press while one runs is
/// refused (logged).
/// </summary>
public sealed class PowerControl(CouchSettings settings, CouchSession session, SessionPorts ports, ILogger log)
{
    private int _running;

    public PowerOutcome Run(PowerAction action, string why)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
            return Done(false, $"power: {PowerActions.Name(action)} asked ({why}) while another power action runs; ignored");
        try { return RunOnce(action, why); }
        finally { Volatile.Write(ref _running, 0); }
    }

    private PowerOutcome RunOnce(PowerAction action, string why)
    {
        log.Line($"power: {PowerActions.Name(action)} chosen ({why})");
        if (action == PowerAction.TvOff)
        {
            var off = TvOff(waitAfter: false) ?? Done(false, "power: tv-off: TV control is off (TvControl); nothing sent");
            // In couch mode the controller is the way back (ControllerWatcher, the shell's next press).
            if (off.Ok && session.State.Load() is { Couch: true }) session.TvSleep.Slept(ports.Clock.UtcNow, why);
            return off;
        }
        if (action == PowerAction.TvOn) return TvOn(why);

        var state = session.State.Load();
        bool couch = state.Couch || state.Entering;
        log.Line($"power: before: {(couch ? "couch mode is on" : "at the desk")}; TV control {(settings.TvControl ? "on" : "off")}");
        if (couch)
        {
            log.Line("power: putting the desk back first, so it is right when the PC wakes or starts");
            Exception? failed = null;
            try
            {
                session.StartRun();
                session.Leave(closeFrontend: true);
            }
            catch (Exception ex) { failed = ex; }
            var after = session.State.Load();
            if (failed is not null || after.Couch || after.Entering)
            {
                log.Warn($"power: the desk could not be put back ({(failed is null ? "the state still says couch" : failed.GetType().Name + ": " + failed.Message)}); the PC stays on");
                // The timer still turns the TV off: nobody is watching it, and it changes nothing on the PC.
                if (action == PowerAction.EverythingOff) TvOff(waitAfter: false);
                return Done(false, "power: stopped before the PC's power: the desk is not back");
            }
            log.Line("power: after leaving: the state says desk");
        }

        if (action == PowerAction.EverythingOff)
        {
            // Leave already sent the TV to sleep when TvOnExit says so (KEYCODE_SLEEP; once is enough).
            bool tvSlept = couch && settings.TvControl && string.Equals(settings.TvOnExit, "sleep", StringComparison.OrdinalIgnoreCase);
            if (tvSlept) { log.Line("power: the TV was sent to sleep on leaving (TvOnExit sleep); not sent again"); WaitForTv(); }
            else if (TvOff(waitAfter: true) is null) log.Line("power: TV control is off (TvControl); the TV is left as it is");
            string off = settings.SleepTimerOffAction.ToLowerInvariant();
            return off switch
            {
                "shutdown" => Pc(PowerAction.ShutDown),
                "desk" => Done(true, "power: everything off: the desk is back and the TV is off; the PC stays on (SleepTimerOffAction desk)"),
                _ => Pc(PowerAction.Sleep),
            };
        }

        // Leave told the TV to go home or to sleep in the background: let it reach the TV first.
        if (couch && settings.TvControl && !string.Equals(settings.TvOnExit, "none", StringComparison.OrdinalIgnoreCase)) WaitForTv();
        return Pc(action);
    }

    /// <summary>The TV driver's off (sleep) command; null when TV control is off.</summary>
    private PowerOutcome? TvOff(bool waitAfter)
    {
        if (!settings.TvControl) return null;
        log.Line("power: tv: before: on as far as is known; sending its off command (the TV driver's sleep)");
        try { ports.Tv.Sleep(); }
        catch (Exception ex)
        {
            log.Warn($"power: tv: {ex.GetType().Name}: {ex.Message}");
            return Done(false, "power: tv: the off command could not be sent");
        }
        log.Line("power: tv: after: off command sent (it goes out in the background)");
        if (waitAfter) WaitForTv();
        return Done(true, "power: tv: off");
    }

    /// <summary>The controller after a TV off: the TV driver's wake and switch to the PC's input (adb on an Android TV).</summary>
    private PowerOutcome TvOn(string why)
    {
        session.TvSleep.Forget();
        if (!settings.TvControl) return Done(false, "power: tv-on: TV control is off (TvControl); nothing sent");
        if (session.State.Load() is not { Couch: true }) return Done(false, $"power: tv-on asked ({why}) at the desk; the TV is left as it is");
        log.Line("power: tv: before: sent to standby by Maru during couch mode; sending its wake and the PC's input");
        try { ports.Tv.WakeAndShowPc(); }
        catch (Exception ex)
        {
            log.Warn($"power: tv: {ex.GetType().Name}: {ex.Message}");
            return Done(false, "power: tv: the wake could not be sent");
        }
        return Done(true, "power: tv: after: wake and the PC's input sent (it goes out in the background)");
    }

    private void WaitForTv()
    {
        int seconds = Math.Clamp(settings.PowerTvOffWaitSeconds, 0, 30);
        if (seconds == 0) return;
        log.Line($"power: waiting {seconds} s so the TV's command goes out before the PC's power changes (PowerTvOffWaitSeconds)");
        ports.Clock.Sleep(TimeSpan.FromSeconds(seconds));
    }

    private PowerOutcome Pc(PowerAction action)
    {
        string what = action switch { PowerAction.ShutDown => "shut down", PowerAction.Restart => "restart", _ => "sleep" };
        log.Line($"power: pc: before: on, the desk as it was; asking Windows to {what}");
        try
        {
            switch (action)
            {
                case PowerAction.ShutDown: ports.Power.ShutDown(); break;
                case PowerAction.Restart: ports.Power.Restart(); break;
                default: ports.Power.Sleep(); break;
            }
        }
        catch (Exception ex)
        {
            log.Warn($"power: pc: Windows refused to {what}: {ex.GetType().Name}: {ex.Message}");
            return Done(false, $"power: pc: could not {what}");
        }
        // Sleep returns once the PC is awake again; shut down and restart return while Windows closes.
        return Done(true, action == PowerAction.Sleep ? "power: pc: after: awake again" : $"power: pc: after: Windows is closing to {what}");
    }

    private PowerOutcome Done(bool ok, string line)
    {
        if (ok) log.Line(line);
        else log.Warn(line);
        return new(ok, line);
    }
}

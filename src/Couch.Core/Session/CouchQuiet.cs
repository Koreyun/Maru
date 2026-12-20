using Couch.Core.Logging;
using Couch.Core.Settings;
using Couch.Core.Support;
using Serilog;

namespace Couch.Core.Session;

/// <summary>
/// A quiet couch: notification banners off, Windows Update's
/// restarts held, other programs' taskbar flashes stopped, Windows' Auto HDR on (so an SDR game
/// never freezes the TV), for as long as couch mode runs. Each is
/// its own setting and its own Enter step: what it replaces is read and saved in the state BEFORE
/// it changes anything, so Leave, a rollback and crash recovery put back exactly that, and a value
/// that was not there is removed again. Every change is logged before, as it acts, and after.
///
/// A part that fails never stops couch mode: the TV still comes on, the line says what could not be
/// done, and whatever was saved is still put back on the way out.
/// </summary>
public sealed class CouchQuiet(CouchSettings settings, SessionPorts ports, ILogger log)
{
    private volatile bool _watching;

    /// <summary>The Enter steps, in order (called by CouchSession.Enter with its Mark, which saves the state).</summary>
    public void Enter(CouchState s, Action<CouchState, string> mark)
    {
        // A part switched off changes nothing and says nothing, like DisableWindowAnimationsInCouchMode.
        if (settings.DoNotDisturbInCouchMode) Guard("do not disturb", () => DoNotDisturbOn(s, mark));
        if (settings.HoldUpdateRestartsInCouchMode) Guard("update restarts", () => HoldUpdates(s, mark));
        if (settings.StopTaskbarFlashesInCouchMode)
        {
            mark(s, EnterStep.TaskbarFlashes);
            Guard("taskbar flashes", WatchFlashes);
        }
        if (settings.AutoHdrInCouchMode) Guard("auto hdr", () => AutoHdrOn(s, mark));
    }

    private void AutoHdrOn(CouchState s, Action<CouchState, string> mark)
    {
        var before = ports.AutoHdr.Read();
        log.Line($"auto hdr: before: {before.Describe}");
        if (before.Saved.Length == 0)
        {
            log.Line("auto hdr: not available on this PC; nothing changed");
            return;
        }
        if (before.On == true)
        {
            log.Line("auto hdr: already on; left as it is, and left on at the desk");
            return;
        }
        // A restore that failed last time kept the person's own value here: never overwrite it.
        if (s.SavedAutoHdr.Length > 0) log.Line($"auto hdr: the value from before an earlier session is still to be put back ({SavedValues.Describe(s.SavedAutoHdr)}); kept");
        else s.SavedAutoHdr = before.Saved;
        mark(s, EnterStep.AutoHdr);
        log.Line("auto hdr: turning Auto HDR on for couch mode, so a game that is not HDR never reaches the TV in HDR as SDR (AutoHdrInCouchMode)");
        ports.AutoHdr.TurnOn();
        log.Line($"auto hdr: after: {ports.AutoHdr.Read().Describe}");
    }

    private void DoNotDisturbOn(CouchState s, Action<CouchState, string> mark)
    {
        var before = ports.DoNotDisturb.Read();
        log.Line($"do not disturb: before: {before.Describe}");
        if (before.Saved.Length == 0)
        {
            log.Line("do not disturb: not available on this PC; nothing changed");
            return;
        }
        if (before.On == true)
        {
            log.Line("do not disturb: already on; left as it is, and left on at the desk");
            return;
        }
        // Saved (with the step) before anything changes: a crash right after still puts it back.
        // A restore that half worked last time left one of the two switches off: the person's own
        // values from before that session are kept, never overwritten by the half.
        // Switched on by the person since (not the value saved, and not off): theirs, read afresh.
        if (s.SavedDoNotDisturb.Length > 0 && LeftFrom(before.Saved, s.SavedDoNotDisturb)) log.Line($"do not disturb: the value from before an earlier session is still to be put back ({SavedValues.Describe(s.SavedDoNotDisturb)}); kept");
        else s.SavedDoNotDisturb = before.Saved;
        mark(s, EnterStep.DoNotDisturb);
        log.Line("do not disturb: turning notification banners off for couch mode (DoNotDisturbInCouchMode)");
        ports.DoNotDisturb.TurnOn();
        log.Line($"do not disturb: after: {ports.DoNotDisturb.Read().Describe}");
    }

    /// <summary>Every switch is off or as saved: what a restore that half worked leaves.</summary>
    private static bool LeftFrom(string now, string saved)
    {
        var old = SavedValues.Decode(saved);
        return SavedValues.Decode(now).All(v => v.Value == 0 || old.Any(o => o.Key == v.Key && o.Value == v.Value));
    }

    private void HoldUpdates(CouchState s, Action<CouchState, string> mark)
    {
        var before = ports.UpdateRestarts.Read();
        log.Line($"update restarts: before: {before.Describe}");
        if (before.Saved.Length == 0)
        {
            log.Line("update restarts: Windows Update's active hours cannot be read on this PC; nothing changed");
            return;
        }
        if (UpdateHoldRule.Plan(before, settings.UpdateHoldHours) is not { } hours)
        {
            log.Line($"update restarts: the active hours already cover the next {settings.UpdateHoldHours} h; left as they are");
            return;
        }
        // A restore that failed last time kept the person's own hours here: never overwrite them with
        // the hours still held from that session.
        if (s.SavedActiveHours.Length > 0) log.Line($"update restarts: the hours from before an earlier session are still to be put back ({SavedValues.Describe(s.SavedActiveHours)}); kept");
        else s.SavedActiveHours = before.Saved;
        mark(s, EnterStep.UpdateHold);
        log.Line($"update restarts: active hours {hours.Start}:00 to {hours.End}:00 for couch mode, so Windows Update does not restart the PC (HoldUpdateRestartsInCouchMode, UpdateHoldHours {settings.UpdateHoldHours})");
        ports.UpdateRestarts.Hold(hours.Start, hours.End);
        log.Line($"update restarts: after: {ports.UpdateRestarts.Read().Describe}");
    }

    private void WatchFlashes()
    {
        _watching = true;
        ports.Flashes.Watch(OnFlash);
        log.Line("taskbar flashes: watching other programs' attention flashes for couch mode (StopTaskbarFlashesInCouchMode); nothing in Windows is changed");
    }

    /// <summary>A program's taskbar button started flashing: stopped while couch mode runs, logged.</summary>
    public void OnFlash(FlashSeen flash)
    {
        if (!_watching) return;
        try
        {
            log.Line($"taskbar flash: before: {flash.Describe} is flashing for attention; stopping it (StopTaskbarFlashesInCouchMode)");
            bool stopped = ports.Flashes.StopFlash(flash.Window);
            log.Line($"taskbar flash: after: {(stopped ? "stopped" : "Windows did not stop it (the window may be gone)")}");
        }
        catch (Exception ex) { log.Warn($"taskbar flash: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>Undoes one quiet step (a rollback). True when the step is one of these.</summary>
    public bool Undo(string step, CouchState s, string who)
    {
        switch (step)
        {
            case EnterStep.DoNotDisturb: RestoreDoNotDisturb(s, who); return true;
            case EnterStep.UpdateHold: RestoreUpdates(s, who); return true;
            case EnterStep.TaskbarFlashes: StopWatching(who); return true;
            case EnterStep.AutoHdr: RestoreAutoHdr(s, who); return true;
            default: return false;
        }
    }

    /// <summary>Leave: everything put back, each guarded so one failing never skips the rest.</summary>
    public void Leave(CouchState s)
    {
        Guard("do not disturb", () => RestoreDoNotDisturb(s, "leave"));
        Guard("update restarts", () => RestoreUpdates(s, "leave"));
        Guard("taskbar flashes", () => StopWatching("leave"));
        Guard("auto hdr", () => RestoreAutoHdr(s, "leave"));
    }

    /// <summary>Puts Auto HDR back from the state; nothing saved means nothing was changed.</summary>
    public void RestoreAutoHdr(CouchState s, string who)
    {
        if (s.SavedAutoHdr.Length == 0)
        {
            if (settings.AutoHdrInCouchMode) log.Line($"{who}: auto hdr: nothing saved (couch mode did not change it); left as it is");
            return;
        }
        log.Line($"{who}: auto hdr: before: {ports.AutoHdr.Read().Describe}; putting back {SavedValues.Describe(s.SavedAutoHdr)}");
        ports.AutoHdr.Restore(s.SavedAutoHdr);
        // Forgotten only once it is back, as with do not disturb.
        s.SavedAutoHdr = "";
        log.Line($"{who}: auto hdr: after: {ports.AutoHdr.Read().Describe}");
    }

    /// <summary>Puts the notification switches back from the state; nothing saved means nothing was changed.</summary>
    public void RestoreDoNotDisturb(CouchState s, string who)
    {
        if (s.SavedDoNotDisturb.Length == 0)
        {
            if (settings.DoNotDisturbInCouchMode) log.Line($"{who}: do not disturb: nothing saved (couch mode did not change it); left as it is");
            return;
        }
        log.Line($"{who}: do not disturb: before: {ports.DoNotDisturb.Read().Describe}; putting back {SavedValues.Describe(s.SavedDoNotDisturb)}");
        ports.DoNotDisturb.Restore(s.SavedDoNotDisturb);
        // Forgotten only once it is back: a restore that throws keeps the value for the next Leave,
        // rollback or recovery (the next Enter finds banners already off and keeps it too).
        s.SavedDoNotDisturb = "";
        log.Line($"{who}: do not disturb: after: {ports.DoNotDisturb.Read().Describe}");
    }

    public void RestoreUpdates(CouchState s, string who)
    {
        if (s.SavedActiveHours.Length == 0)
        {
            if (settings.HoldUpdateRestartsInCouchMode) log.Line($"{who}: update restarts: nothing saved (couch mode did not move the active hours); left as they are");
            return;
        }
        log.Line($"{who}: update restarts: before: {ports.UpdateRestarts.Read().Describe}; putting back {SavedValues.Describe(s.SavedActiveHours)}");
        ports.UpdateRestarts.Restore(s.SavedActiveHours);
        s.SavedActiveHours = "";
        log.Line($"{who}: update restarts: after: {ports.UpdateRestarts.Read().Describe}");
    }

    private void StopWatching(string who)
    {
        bool was = _watching;
        _watching = false;
        ports.Flashes.Unwatch();
        if (was || settings.StopTaskbarFlashesInCouchMode) log.Line($"{who}: taskbar flashes: no longer watched (nothing in Windows to put back)");
    }

    private void Guard(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not CrashTestException)
        {
            log.Warn($"{what}: {ex.GetType().Name}: {ex.Message}; carrying on (whatever was saved is still put back at the desk)");
        }
    }
}

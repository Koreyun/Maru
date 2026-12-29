namespace Couch.Core.Session;

// The ports of a quiet couch and the power menu.
// Platform.Windows implements them; tests fake them; DryRun wraps every one that changes
// something. What each change replaced is read first and kept in CouchState as the port's own
// "saved" text (SavedValues), so Leave, a rollback and crash recovery put back exactly that.

/// <summary>A reading of something couch mode changes and puts back.</summary>
/// <param name="Saved">What to put back later, in the port's own words (SavedValues text). Never shown.</param>
/// <param name="On">Is it already in the state couch mode wants (do not disturb on)? Null: not known.</param>
/// <param name="Describe">One line for the log.</param>
public sealed record QuietReading(string Saved, bool? On, string Describe);

/// <summary>
/// Windows' notification banners. Windows has no supported way for a desktop program to turn
/// Focus or Do not disturb on (FocusSessionManager is a Limited Access Feature that needs a
/// token from Microsoft and package identity), so the Windows side writes the per-user switches
/// the Settings app writes for "Notifications", and reads the documented
/// SHQueryUserNotificationState for the log.
/// </summary>
public interface IDoNotDisturb
{
    QuietReading Read();

    /// <summary>Notification banners off. Throws when it cannot.</summary>
    void TurnOn();

    /// <summary>Puts back exactly what <see cref="QuietReading.Saved"/> said (a value that was not there is removed again).</summary>
    void Restore(string saved);
}

/// <summary>Windows Update's active hours: the hours it never restarts the PC by itself.</summary>
/// <param name="Saved">What to put back later (SavedValues text). Never shown.</param>
/// <param name="Start">First active hour (0-23), or null when none is set.</param>
/// <param name="End">The hour active hours end (0-23), or null when none is set.</param>
/// <param name="Automatic">Windows adjusts the hours itself from use (the person's own hours are then not used).</param>
/// <param name="LocalHour">The hour now on this PC's clock (0-23).</param>
public sealed record ActiveHours(string Saved, int? Start, int? End, bool Automatic, int LocalHour, string Describe);

public interface IUpdateRestarts
{
    ActiveHours Read();

    /// <summary>Active hours from <paramref name="startHour"/> to <paramref name="endHour"/>, set by hand (not automatic). Throws when it cannot.</summary>
    void Hold(int startHour, int endHour);

    /// <summary>Puts back exactly what <see cref="ActiveHours.Saved"/> said.</summary>
    void Restore(string saved);
}

/// <summary>
/// Windows' Auto HDR: SDR games drawn as HDR on a screen in HDR. With it off, a full-screen SDR
/// game on the TV in HDR froze an LG OLED's own software outright (2026-12-13);
/// with it on, the TV gets the same HDR signal as Maru's own screens. The Windows side writes the
/// per-user switch behind Settings, Display, HDR, "Auto HDR".
/// </summary>
public interface IAutoHdr
{
    /// <summary><see cref="QuietReading.On"/>: Auto HDR is on.</summary>
    QuietReading Read();

    /// <summary>Auto HDR on. Throws when it cannot.</summary>
    void TurnOn();

    /// <summary>Puts back exactly what <see cref="QuietReading.Saved"/> said (a value that was not there is removed again).</summary>
    void Restore(string saved);
}

/// <summary>A window that started flashing for attention (its taskbar button).</summary>
public sealed record FlashSeen(nint Window, string Describe);

/// <summary>
/// Attention flashes of other programs' taskbar buttons. Watching changes nothing in Windows (a
/// shell hook, HSHELL_FLASH); stopping one is FlashWindowEx with FLASHW_STOP on that window.
/// </summary>
public interface ITaskbarFlashes
{
    /// <summary>Starts watching; <paramref name="flashed"/> is called on the watcher's own thread. A second call replaces the first.</summary>
    void Watch(Action<FlashSeen> flashed);

    /// <summary>Stops watching. Nothing when not watching.</summary>
    void Unwatch();

    /// <summary>Stops this window's flash. False when Windows refused or the window is gone.</summary>
    bool StopFlash(nint window);
}

/// <summary>
/// Windows' own "turn off the screen after": held off while couch mode runs. Windows counts the
/// keyboard, the mouse and playing video, not a paused app watched from the couch.
/// </summary>
public interface IScreenAwake
{
    /// <summary>Asks Windows to leave the screens on, or takes that back. Windows drops it by itself when the process ends.</summary>
    void Hold(bool on);
}

/// <summary>The PC's power. Every call goes through DryRun unless the agent runs --live.</summary>
public interface IPower
{
    /// <summary>Sleep (not hibernate), as Start, Power, Sleep. Returns once the PC is awake again. Throws when Windows refused.</summary>
    void Sleep();

    /// <summary>Shut down, as Start, Power, Shut down (programs may still ask to save). Throws when Windows refused.</summary>
    void ShutDown();

    /// <summary>Restart (programs may still ask to save). Throws when Windows refused.</summary>
    void Restart();
}

/// <summary>Nothing to read or change (screenshots, setup's rehearsal, a session not wired with the real ones).</summary>
public sealed class NoQuiet : IDoNotDisturb, IUpdateRestarts, ITaskbarFlashes, IPower, IAutoHdr, IScreenAwake
{
    public static readonly NoQuiet Instance = new();

    QuietReading IDoNotDisturb.Read() => new("", null, "not available here");
    void IDoNotDisturb.TurnOn() => throw new NotSupportedException("do not disturb is not available here");
    void IDoNotDisturb.Restore(string saved) { }

    QuietReading IAutoHdr.Read() => new("", null, "not available here");
    void IAutoHdr.TurnOn() => throw new NotSupportedException("Auto HDR is not available here");
    void IAutoHdr.Restore(string saved) { }

    ActiveHours IUpdateRestarts.Read() => new("", null, null, false, 0, "not available here");
    public void Hold(int startHour, int endHour) => throw new NotSupportedException("active hours are not available here");
    void IUpdateRestarts.Restore(string saved) { }

    public void Watch(Action<FlashSeen> flashed) { }
    public void Unwatch() { }
    public bool StopFlash(nint window) => false;

    void IScreenAwake.Hold(bool on) { }

    public void Sleep() => throw new NotSupportedException("power is not available here");
    public void ShutDown() => throw new NotSupportedException("power is not available here");
    public void Restart() => throw new NotSupportedException("power is not available here");
}

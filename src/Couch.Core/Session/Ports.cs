using Couch.Core.Displays;

namespace Couch.Core.Session;

// Everything the session rules need from the outside world. Core only sees these
// interfaces; Platform.Windows and Couch.Tv implement them; tests fake them; the DryRun
// decorators wrap every call that would change something.

/// <summary>Time, so tests can run a 90-second grace period in no time.</summary>
public interface IClock
{
    DateTime UtcNow { get; }

    /// <summary>When this Windows session started (captures are valid only until a restart).</summary>
    DateTime BootTimeUtc { get; }

    void Sleep(TimeSpan duration);
}

/// <summary>
/// Serialises entering and leaving across the watcher, the resume task and manual runs.
/// Like the prototype's mutex, it waits up to the timeout and then carries on anyway (logged).
/// </summary>
public interface ISessionLock
{
    IDisposable Acquire(TimeSpan timeout);
}

/// <summary>The whole screen arrangement, read and applied in one step.</summary>
public interface IDisplays
{
    DisplayReport Read();

    /// <summary>The current arrangement exactly as Windows describes it, or null. Read only.</summary>
    byte[]? Snapshot();

    /// <summary>Applies a captured arrangement in one step. 0 = ok, else the Windows error.</summary>
    int Restore(byte[] snapshot);

    /// <summary>Current Win+P preset: 1 internal, 2 clone, 4 extend, 8 external, 0 unknown.</summary>
    uint CurrentTopology();

    int SetTopology(uint topology);
}

/// <summary>
/// The step-by-step screen switch the prototype did with NirSoft MultiMonitorTool, now done with
/// Windows' own display settings (WindowsDisplaySteps). It keeps MultiMonitorTool's command
/// words, so the switching rules and saved .cfg layouts stay as they were:
/// /enable ID…, /disable ID…, /SetPrimary ID, /SaveConfig "file", /LoadConfig "file". An ID is a
/// short monitor ID (GSM5CE9) or an output name (\\.\DISPLAY3). See DisplayStepPlanner.
/// </summary>
public interface IDisplaySteps
{
    bool Available { get; }

    /// <summary>What does the steps, for the log.</summary>
    string Name { get; }

    /// <summary>Does one step and returns once Windows has applied it.</summary>
    void Run(string arguments);
}

public sealed record HdrScreen(uint TargetId, bool Supported, bool Enabled, string Description);

public interface IHdr
{
    IReadOnlyList<HdrScreen> Read();

    /// <summary>HDR off and on again for every screen in use that has it on. Returns a log text.</summary>
    string Refresh(int holdMilliseconds);
}

public sealed record AudioDevice(string Id, string Name);

public interface IAudio
{
    /// <summary>The default playback device's ID, or null.</summary>
    string? DefaultPlaybackId();

    /// <summary>Active playback devices.</summary>
    IReadOnlyList<AudioDevice> PlaybackDevices();

    /// <summary>Makes this device the default (console and multimedia roles). Throws if it cannot.</summary>
    void SetDefault(string id);

    /// <summary>The default communications device's ID, or null.</summary>
    string? DefaultCommunicationsId();

    /// <summary>Makes this device the default communications device. Throws if it cannot.</summary>
    void SetDefaultCommunications(string id);
}

/// <summary>The TV, as a brand driver sees it. Sends never block the session.</summary>
public interface ITv
{
    /// <summary>Wake it and switch to the PC's input.</summary>
    void WakeAndShowPc();
    void GoHome();
    void Sleep();
}

public interface IController
{
    /// <summary>Bit mask of connected controllers: XInput's slots (bit 0 = slot 0), then from bit 4 the PlayStation and Switch ones.</summary>
    int ConnectedMask();

    /// <summary>Is a present, working HID device with this hardware ID part plugged in?</summary>
    bool HidDevicePresent(string hardwareIdPart);
}

public interface IIdle
{
    /// <summary>Seconds since the last keyboard or mouse input.</summary>
    int IdleSeconds();

    /// <summary>Windows' "turn off the screen after" time on mains power, or null.</summary>
    int? ScreenOffSeconds();
}

/// <summary>Desk windows, the animation setting and the pointer.</summary>
public interface IDesktop
{
    /// <summary>One line per window, front-most first: handle|state|left|top|right|bottom.</summary>
    IReadOnlyList<string> SaveWindows();

    /// <summary>Puts the windows back; returns how many. A program that does not answer never holds this up.</summary>
    int RestoreWindows(IReadOnlyList<string> lines);

    /// <summary>The programs whose windows the last RestoreWindows passed over because they did not answer.</summary>
    IReadOnlyList<string> NotAnswering => [];

    /// <summary>1 on, 0 off, -1 unknown.</summary>
    int GetMinAnimate();
    void SetMinAnimate(int value);

    /// <summary>Moves the mouse one pixel and back so sleeping screens turn on.</summary>
    void WakeDisplay();
    void ParkCursor();
    void CenterCursor();

    /// <summary>Where the mouse pointer is, or null when it cannot be read.</summary>
    (int X, int Y)? PointerAt() => null;

    /// <summary>Puts the pointer there; false, and nothing moved, when no screen in use shows that place.</summary>
    bool MovePointer(int x, int y) => false;
}

/// <summary>Playnite Fullscreen or Steam Big Picture.</summary>
public interface IFrontend
{
    bool IsOpen();

    /// <summary>Open and with a window on screen.</summary>
    bool HasWindow();

    /// <summary>Starts it; returns the line for the log.</summary>
    string Start();

    /// <summary>Asks it to close; returns the line for the log.</summary>
    string Close();

    /// <summary>
    /// How the frontend's process last seen running ended: its exit code once it has exited,
    /// null while it runs or when it is not known (Playnite, Steam, a fake). ShellExitRule reads it.
    /// </summary>
    int? ExitCode() => null;

    /// <summary>It can be started held (the Maru shell): ready behind the scenes, no window until <see cref="ScreensReady"/>.</summary>
    bool CanStartHeld => false;

    /// <summary>
    /// Starts it held (ShellStartsDuringSwitch): it loads while the screens switch and opens its
    /// window only after <see cref="ScreensReady"/> (or after 10 s on its own). Returns the log line.
    /// </summary>
    string StartHeld() => Start();

    /// <summary>The screens are on the TV: a frontend started held may open its window now.</summary>
    void ScreensReady() { }
}

/// <summary>The loading screen that covers the switch-over.</summary>
public interface ICurtain
{
    /// <summary>Shows it with this text and waits until it is really on screen (up to 8 s).</summary>
    void Show(string text);

    /// <summary>
    /// Shows it for a game the shell is starting: this text over the game's art (the shell's
    /// frosted art file, and its logo, either may be null), and waits until it is really on screen.
    /// </summary>
    void ShowForGame(string text, string? artFile, string? logoFile) => Show(text);

    /// <summary>
    /// Starts showing it and returns at once (CurtainOverlapsEnter): couch mode does its quiet
    /// steps while the loading screen's process starts, then <see cref="WaitShown"/> before the
    /// screens change. By default the same as <see cref="Show"/>.
    /// </summary>
    void Begin(string text) => Show(text);

    /// <summary>Waits until what <see cref="Begin"/> started is really on screen (up to 8 s).</summary>
    void WaitShown() { }

    /// <summary>
    /// A question on it, with a quiet line under it (PictureCheck). Returns at once, and is called again
    /// each time the line changes.
    /// </summary>
    void Ask(string question, string detail) => Show(question);

    /// <summary>Hides it; its process stays ready for the way back.</summary>
    void Hide();

    /// <summary>Hides it and ends its process.</summary>
    void End();

    /// <summary>Tells it the sound output moved, so its tone follows.</summary>
    void AudioChanged();
}

using Couch.Core.Displays;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Session;

/// <summary>
/// Decorators for every port that can change something. Reads go to the real thing; every
/// change is logged as "dry-run: would ..." and not made. The agent uses these unless it is
/// started with --live. Each returns what the real call returns on success, so the rules run
/// their normal path.
/// </summary>
public static class DryRun
{
    public const string Prefix = "dry-run: would ";

    public static SessionPorts Wrap(SessionPorts real, ILogger log) => real with
    {
        Displays = new Displays(real.Displays, log),
        DisplaySteps = new DisplaySteps(real.DisplaySteps, log),
        Hdr = new Hdr(real.Hdr, log),
        Audio = new Audio(real.Audio, log),
        Tv = new Tv(log),
        Desktop = new Desktop(real.Desktop, log),
        Frontend = new Frontend(real.Frontend),
        Curtain = new Curtain(log),
        DisplayModes = new DisplayModes(real.DisplayModes, log),
        TvPicture = new TvPicture(real.TvPicture, log),
        DoNotDisturb = new DoNotDisturb(real.DoNotDisturb, log),
        UpdateRestarts = new UpdateRestarts(real.UpdateRestarts, log),
        Flashes = new Flashes(real.Flashes, log),
        AutoHdr = new AutoHdr(real.AutoHdr, log),
        Power = new Power(log),
        ScreenAwake = new ScreenAwake(log),
        TvVolume = new TvVolume(log),
        DesktopIcons = new DesktopIcons(real.DesktopIcons, log),
        // Nothing was switched, so there is nothing to ask about.
        PictureAnswer = null,
        // Controller, Idle, Clock, Lock and Files only read or wait. Files point at the
        // dry-run folder (see SessionFiles), so a dry run never touches a real run's state.
    };

    private static void Would(ILogger log, string what) => log.Line(Prefix + what);

    public sealed class Displays(IDisplays real, ILogger log) : IDisplays
    {
        public DisplayReport Read() => real.Read();
        public byte[]? Snapshot() => real.Snapshot();
        public uint CurrentTopology() => real.CurrentTopology();
        public int Restore(byte[] snapshot) { Would(log, $"apply a captured screen arrangement ({snapshot.Length} bytes)"); return 0; }
        public int SetTopology(uint topology) { Would(log, $"switch to Win+P preset {topology}"); return 0; }
    }

    /// <summary>Lists, reads and the driver's test-only check (CDS_TEST) go to the real thing; a mode is never applied.</summary>
    public sealed class DisplayModes(IDisplayModes real, ILogger log) : IDisplayModes
    {
        public IReadOnlyList<DisplayMode> List(string monitorId) => real.List(monitorId);
        public DisplayMode? Current(string monitorId) => real.Current(monitorId);
        public int Test(string monitorId, DisplayMode mode) => real.Test(monitorId, mode);
        public int Apply(string monitorId, DisplayMode mode) { Would(log, $"switch screen {monitorId} to {mode}"); return 0; }
        public int Restore(string monitorId, DisplayMode previous) { Would(log, $"put screen {monitorId} back to {previous}"); return 0; }
    }

    /// <summary>Modes, HDR and the driver's test-only check (CDS_TEST) are read for real; a mode or HDR is never changed.</summary>
    public sealed class TvPicture(ITvPicture real, ILogger log) : ITvPicture
    {
        public IReadOnlyList<DisplayMode> Modes(string monitorId) => real.Modes(monitorId);
        public DisplayMode? Mode(string monitorId) => real.Mode(monitorId);
        public int TestMode(string monitorId, DisplayMode mode) => real.TestMode(monitorId, mode);
        public HdrState? Hdr(string monitorId) => real.Hdr(monitorId);
        public int SetMode(string monitorId, DisplayMode mode) { Would(log, $"switch screen {monitorId} to {mode}"); return 0; }
        public int SetHdr(string monitorId, bool on) { Would(log, $"switch HDR {(on ? "on" : "off")} on screen {monitorId}"); return 0; }
    }

    public sealed class DisplaySteps(IDisplaySteps real, ILogger log) : IDisplaySteps
    {
        public bool Available => real.Available;
        public string Name => real.Name;
        public void Run(string arguments) => Would(log, $"change the screens: {arguments}");
    }

    public sealed class Hdr(IHdr real, ILogger log) : IHdr
    {
        public IReadOnlyList<HdrScreen> Read() => real.Read();
        public string Refresh(int holdMilliseconds)
        {
            var on = real.Read().Where(h => h.Enabled).Select(h => h.TargetId).ToList();
            Would(log, $"switch HDR off for {holdMilliseconds} ms and on again on screen(s) [{string.Join(", ", on)}]");
            return on.Count == 0 ? "no screen has HDR on" : string.Join("; ", on.Select(t => $"screen {t} (dry run)"));
        }
    }

    public sealed class Audio(IAudio real, ILogger log) : IAudio
    {
        public string? DefaultPlaybackId() => real.DefaultPlaybackId();
        public IReadOnlyList<AudioDevice> PlaybackDevices() => real.PlaybackDevices();
        public void SetDefault(string id) => Would(log, $"make {id} the default sound device");
        public string? DefaultCommunicationsId() => real.DefaultCommunicationsId();
        public void SetDefaultCommunications(string id) => Would(log, $"make {id} the default communications device");
    }

    public sealed class Tv(ILogger log) : ITv
    {
        public void WakeAndShowPc() => Would(log, "wake the TV and switch it to the PC's input");
        public void GoHome() => Would(log, "send the TV to its home screen");
        public void Sleep() => Would(log, "put the TV to sleep");
    }

    /// <summary>Nothing is pressed on the TV in a dry run (or the desk simulation): each press is only logged.</summary>
    public sealed class TvVolume(ILogger log) : Couch.Core.Audio.ITvVolume
    {
        public void Press(Couch.Core.Audio.TvVolumeKey key, int times) =>
            Would(log, $"press the TV's volume {Couch.Core.Audio.TvVolumeKeys.Name(key)} {times} time{(times == 1 ? "" : "s")}");
    }

    public sealed class Desktop(IDesktop real, ILogger log) : IDesktop
    {
        public IReadOnlyList<string> SaveWindows() => real.SaveWindows();
        public int RestoreWindows(IReadOnlyList<string> lines) { Would(log, $"put {lines.Count} windows back"); return lines.Count; }
        public int GetMinAnimate() => real.GetMinAnimate();
        public void SetMinAnimate(int value) => Would(log, $"set window animations to {value}");
        public void WakeDisplay() => Would(log, "nudge the mouse to wake the screens");
        public void ParkCursor() => Would(log, "park the mouse pointer in the corner");
        public void CenterCursor() => Would(log, "centre the mouse pointer");
        public (int X, int Y)? PointerAt() => real.PointerAt();
        public bool MovePointer(int x, int y) { Would(log, $"put the mouse pointer back at {x}, {y}"); return true; }
    }

    public sealed class DesktopIcons(Couch.Core.Desktop.IDesktopIcons real, ILogger log) : Couch.Core.Desktop.IDesktopIcons
    {
        public Couch.Core.Desktop.DesktopIconsReading Read() => real.Read();
        public int Place(IReadOnlyList<Couch.Core.Desktop.DesktopIcon> icons) { Would(log, $"put {icons.Count} desktop icons back"); return icons.Count; }
    }

    public sealed class Frontend(IFrontend real) : IFrontend
    {
        public bool IsOpen() => real.IsOpen();
        public bool HasWindow() => real.HasWindow();
        public string Start() => Prefix + "start the frontend";
        public string Close() => Prefix + "ask the frontend to close";
        public int? ExitCode() => real.ExitCode();
    }

    public sealed class Curtain(ILogger log) : ICurtain
    {
        public void Show(string text) => Would(log, $"show the loading screen \"{text}\"");
        public void Hide() => Would(log, "hide the loading screen");
        public void End() => Would(log, "end the loading screen");
        public void AudioChanged() => Would(log, "tell the loading screen the sound moved");
    }

    /// <summary>Reads go to the real switches; turning banners off and putting them back are only logged.</summary>
    public sealed class DoNotDisturb(IDoNotDisturb real, ILogger log) : IDoNotDisturb
    {
        public QuietReading Read() => real.Read();
        public void TurnOn() => Would(log, "turn Windows notification banners off (do not disturb)");
        public void Restore(string saved) => Would(log, $"put the notification switches back: {SavedValues.Describe(saved)}");
    }

    /// <summary>Reads go to the real switch; turning Auto HDR on and putting it back are only logged.</summary>
    public sealed class AutoHdr(IAutoHdr real, ILogger log) : IAutoHdr
    {
        public QuietReading Read() => real.Read();
        public void TurnOn() => Would(log, "turn Windows' Auto HDR on");
        public void Restore(string saved) => Would(log, $"put Auto HDR back: {SavedValues.Describe(saved)}");
    }

    /// <summary>Reads go to the real active hours; moving them and putting them back are only logged.</summary>
    public sealed class UpdateRestarts(IUpdateRestarts real, ILogger log) : IUpdateRestarts
    {
        public ActiveHours Read() => real.Read();
        public void Hold(int startHour, int endHour) => Would(log, $"set Windows Update's active hours to {startHour}:00 to {endHour}:00");
        public void Restore(string saved) => Would(log, $"put Windows Update's active hours back: {SavedValues.Describe(saved)}");
    }

    /// <summary>Watching changes nothing, so it is real; stopping another program's flash is only logged.</summary>
    public sealed class Flashes(ITaskbarFlashes real, ILogger log) : ITaskbarFlashes
    {
        public void Watch(Action<FlashSeen> flashed) => real.Watch(flashed);
        public void Unwatch() => real.Unwatch();
        public bool StopFlash(nint window) { Would(log, $"stop the taskbar flash of window {window}"); return true; }
    }

    public sealed class ScreenAwake(ILogger log) : IScreenAwake
    {
        public void Hold(bool on) => Would(log, on ? "keep Windows from turning the screens off" : "let Windows turn the screens off again");
    }

    /// <summary>The PC never sleeps, shuts down or restarts in a dry run.</summary>
    public sealed class Power(ILogger log) : IPower
    {
        public void Sleep() => Would(log, "put the PC to sleep");
        public void ShutDown() => Would(log, "shut the PC down");
        public void Restart() => Would(log, "restart the PC");
    }
}

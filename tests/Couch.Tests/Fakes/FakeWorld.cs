using Couch.Core.Displays;
using Couch.Core.Session;
using Couch.Core.Settings;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Couch.Tests.Fakes;

/// <summary>
/// A pretend PC, TV and controller for the session tests: the owner's real screens (LG
/// GSM5CE9 main, AOC2590 portrait, Hisense HEC002F), a clock that jumps instead of waiting,
/// and one journal that records log lines and hardware calls in order.
/// </summary>
public sealed class FakeWorld
{
    private readonly object _gate = new();
    public List<string> Journal { get; } = [];

    public void Note(string line) { lock (_gate) Journal.Add(line); }

    public List<string> LogLines()
    {
        lock (_gate) return Journal.Where(l => !l.StartsWith("hw: ")).ToList();
    }

    public List<string> Hardware()
    {
        lock (_gate) return Journal.Where(l => l.StartsWith("hw: ")).Select(l => l[4..]).ToList();
    }

    public FakeWorld(CouchSettings? settings = null)
    {
        Settings = settings ?? TestPc.Settings;
        Log = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(new JournalSink(this)).CreateLogger();
        Clock = new FakeClock();
        Displays = new FakeDisplays(this);
        Steps = new FakeDisplaySteps(this);
        Hdr = new FakeHdr(this);
        Audio = new FakeAudio(this);
        Tv = new FakeTv(this);
        Controller = new FakeController();
        Idle = new FakeIdle();
        Desktop = new FakeDesktop(this);
        Frontend = new FakeFrontend(this);
        Curtain = new FakeCurtain(this);
        Modes = new FakeDisplayModes(this);
        DoNotDisturb = new FakeDoNotDisturb(this);
        UpdateRestarts = new FakeUpdateRestarts(this);
        Flashes = new FakeFlashes(this);
        ScreenAwake = new FakeScreenAwake();
        AutoHdr = new FakeAutoHdr(this);
        Power = new FakePower(this);
        Icons = new FakeDesktopIcons(this);
        Files = new FakeFileSystem();
        Lock = new InProcessSessionLock(Log);
        Paths = new SessionFiles(@"C:\Users\test\AppData\Local\Couch");
        State = new JsonStateStore(Files, Paths.State, Log);
    }

    public CouchSettings Settings { get; set; }
    public ILogger Log { get; }
    public FakeClock Clock { get; }
    public FakeDisplays Displays { get; }
    public FakeDisplaySteps Steps { get; }
    public FakeHdr Hdr { get; }
    public FakeAudio Audio { get; }
    public FakeTv Tv { get; }
    public FakeController Controller { get; }
    public FakeIdle Idle { get; }
    public FakeDesktop Desktop { get; }
    public FakeFrontend Frontend { get; }
    public FakeCurtain Curtain { get; }
    public FakeDisplayModes Modes { get; }
    public FakeDoNotDisturb DoNotDisturb { get; }
    public FakeUpdateRestarts UpdateRestarts { get; }
    public FakeFlashes Flashes { get; }
    public FakeScreenAwake ScreenAwake { get; }
    public FakeAutoHdr AutoHdr { get; }
    public FakePower Power { get; }
    public FakeDesktopIcons Icons { get; }

    /// <summary>Who answers "Can you see this?"; null: it is never asked.</summary>
    public IPictureAnswer? Answer { get; set; }
    public FakeFileSystem Files { get; }
    public ISessionLock Lock { get; set; }
    public SessionFiles Paths { get; }
    public JsonStateStore State { get; }

    public SessionPorts Ports => new(Displays, Steps, Hdr, Audio, Tv, Controller, Idle, Desktop, Frontend, Curtain, Clock, Lock, Files) { DisplayModes = Modes, DoNotDisturb = DoNotDisturb, UpdateRestarts = UpdateRestarts, Flashes = Flashes, ScreenAwake = ScreenAwake, Power = Power, AutoHdr = AutoHdr, DesktopIcons = Icons, PictureAnswer = Answer };

    public CouchSession Session(SessionPorts? ports = null) => new(Settings, ports ?? Ports, Paths, State, Log);

    private sealed class JournalSink(FakeWorld w) : ILogEventSink
    {
        public void Emit(LogEvent e) => w.Note(e.RenderMessage().Trim('"'));
    }
}

public sealed class FakeClock : IClock
{
    private readonly object _gate = new();
    private DateTime _now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

    public DateTime UtcNow { get { lock (_gate) return _now; } }
    public DateTime BootTimeUtc { get; set; } = new(2026, 11, 13, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>Called on every Sleep, after time moved on; lets a test change the world over time.</summary>
    public Action<DateTime>? OnSleep { get; set; }

    public void Sleep(TimeSpan d)
    {
        DateTime now;
        lock (_gate) { _now += d; now = _now; }
        OnSleep?.Invoke(now);
        Thread.Yield();
    }

    public void Advance(TimeSpan d) { lock (_gate) _now += d; }
}

/// <summary>
/// Screens that behave like the owner's PC. A snapshot is the arrangement's name as bytes;
/// restoring it switches to that arrangement, like SetDisplayConfig does.
/// </summary>
public sealed class FakeDisplays(FakeWorld w) : IDisplays
{
    private const string Class = @"{4d36e96e-e325-11ce-bfc1-08002be10318}";

    public string Arrangement { get; set; } = "desk";   // desk | tv | desk+tv
    public int RestoreResult { get; set; }
    public int FailRestoresFirst { get; set; }
    public bool ApplyRestores { get; set; } = true;
    public List<string> Restored { get; } = [];

    public DisplayReport Read()
    {
        static MonitorEntry M(string id, string inst, bool on, bool main, string output) =>
            new($@"MONITOR\{id}\{Class}\{inst}", on, main, output, on ? 3 : 2);
        return Arrangement switch
        {
            "tv" => new DisplayReport(
            [
                M("AOC2590", "0001", false, false, @"\\.\DISPLAY1"),
                M("GSM5CE9", "0006", false, false, @"\\.\DISPLAY1"),
                M("HEC002F", "0000", true, true, @"\\.\DISPLAY3"),
            ], 1),
            "desk-aoc-off" => new DisplayReport(
            [
                M("HEC002F", "0000", false, false, @"\\.\DISPLAY1"),
                M("GSM5CE9", "0006", true, true, @"\\.\DISPLAY1"),
                M("AOC2590", "0001", false, false, @"\\.\DISPLAY2"),
            ], 1),
            "desk+tvmain" => new DisplayReport(
            [
                M("GSM5CE9", "0006", true, false, @"\\.\DISPLAY1"),
                M("AOC2590", "0001", true, false, @"\\.\DISPLAY2"),
                M("HEC002F", "0000", true, true, @"\\.\DISPLAY3"),
            ], 3),
            "desk+tv" => new DisplayReport(
            [
                M("GSM5CE9", "0006", true, true, @"\\.\DISPLAY1"),
                M("AOC2590", "0001", true, false, @"\\.\DISPLAY2"),
                M("HEC002F", "0000", true, false, @"\\.\DISPLAY3"),
            ], 3),
            _ => new DisplayReport(
            [
                M("HEC002F", "0000", false, false, @"\\.\DISPLAY1"),
                M("GSM5CE9", "0006", true, true, @"\\.\DISPLAY1"),
                M("AOC2590", "0001", true, false, @"\\.\DISPLAY2"),
                M("HEC002F", "0000", false, false, @"\\.\DISPLAY3"),
            ], 2),
        };
    }

    public byte[]? Snapshot()
    {
        w.Note("hw: snapshot " + Arrangement);
        // Same sizes as the real captures in the log: 408 bytes for the desk, 208 for the TV.
        return System.Text.Encoding.ASCII.GetBytes(Arrangement.PadRight(Arrangement == "tv" ? 208 : 408));
    }

    public int Restore(byte[] snapshot)
    {
        string target = System.Text.Encoding.ASCII.GetString(snapshot).Trim();
        w.Note("hw: restore " + target);
        Restored.Add(target);
        if (FailRestoresFirst > 0) { FailRestoresFirst--; return 1169; }
        if (RestoreResult != 0) return RestoreResult;
        if (ApplyRestores) { string from = Arrangement; Arrangement = target; w.Audio.DisplaysChanged(from, target); }
        return 0;
    }

    public uint CurrentTopology() => 4;
    public int SetTopology(uint topology) { w.Note($"hw: topology {topology}"); return 0; }
}

public sealed class FakeDisplaySteps(FakeWorld w) : IDisplaySteps
{
    public bool Available { get; set; } = true;
    public string Name => "fake screen steps";
    public List<string> Runs { get; } = [];

    /// <summary>What the tool does to the fake screens (default: nothing).</summary>
    public Action<string>? Effect { get; set; }

    public void Run(string arguments)
    {
        w.Note("hw: steps " + arguments);
        Runs.Add(arguments);
        Effect?.Invoke(arguments);
    }
}

public sealed class FakeHdr(FakeWorld w) : IHdr
{
    public List<int> Refreshes { get; } = [];
    public IReadOnlyList<HdrScreen> Read() => [new HdrScreen(37120, true, true, "LG")];
    public string Refresh(int holdMilliseconds)
    {
        w.Note($"hw: hdr refresh {holdMilliseconds}");
        Refreshes.Add(holdMilliseconds);
        return "screen 37120 off=0; screen 37120 on=0 now on";
    }
}

public sealed class FakeAudio(FakeWorld w) : IAudio
{
    // The desk speakers ID is the one in the prototype's state.json (it was the TV there, but
    // any GUID-shaped ID will do for the tests).
    public const string DeskSpeakers = "{0.0.0.00000000}.{6dfe37c9-e066-4b07-a927-cb03516ea721}";
    public const string Hisense = "{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}";
    public const string Headset = "{0.0.0.00000000}.{22222222-3333-4444-5555-666666666666}";

    public string Default { get; set; } = DeskSpeakers;
    public string Comms { get; set; } = DeskSpeakers;

    /// <summary>Devices not there yet (the desk monitor's HDMI sound appears seconds after its screen).</summary>
    public HashSet<string> Absent { get; } = [];

    /// <summary>More devices, listed first (a desk monitor of the TV's make).</summary>
    public List<AudioDevice> More { get; } = [];

    /// <summary>The next this many reads of the devices fail (the audio service restarting).</summary>
    public int FailNextReads { get; set; }

    /// <summary>Where Windows puts a role whose device disappears.</summary>
    public string WindowsFallback { get; set; } = DeskSpeakers;

    /// <summary>The TV's sound device only exists while the TV is a display, as on the real PC.</summary>
    public IReadOnlyList<AudioDevice> PlaybackDevices()
    {
        if (FailNextReads > 0) { FailNextReads--; throw new System.Runtime.InteropServices.COMException("The audio service is not running"); }
        var list = new List<AudioDevice>(More)
        {
            new(DeskSpeakers, "Speakers (Realtek(R) Audio)"),
            new(Headset, "Headset (USB Audio)"),
        };
        if (w.Displays.Arrangement.Contains("tv")) list.Add(new(Hisense, "HISENSE (NVIDIA High Definition Audio)"));
        list.RemoveAll(d => Absent.Contains(d.Id));
        return list;
    }

    /// <summary>What Windows did in the live test: a new TV display takes every role; a lost one falls back.</summary>
    public void DisplaysChanged(string from, string to)
    {
        if (!from.Contains("tv") && to.Contains("tv")) { Default = Hisense; Comms = Hisense; }
        if (from.Contains("tv") && !to.Contains("tv"))
        {
            if (Default == Hisense) Default = WindowsFallback;
            if (Comms == Hisense) Comms = WindowsFallback;
        }
    }

    public string? DefaultPlaybackId() => Default;
    public string? DefaultCommunicationsId() => Comms;

    public void SetDefault(string id)
    {
        w.Note("hw: audio default " + id);
        if (!PlaybackDevices().Any(d => d.Id == id)) throw new InvalidOperationException("No enabled AudioDevice found with that ID");
        Default = id;
    }

    public void SetDefaultCommunications(string id)
    {
        w.Note("hw: audio comms " + id);
        if (!PlaybackDevices().Any(d => d.Id == id)) throw new InvalidOperationException("No enabled AudioDevice found with that ID");
        Comms = id;
    }
}

public sealed class FakeTv(FakeWorld w) : ITv
{
    public void WakeAndShowPc() { w.Note("hw: tv wake"); w.Log.Information("{Line:l}", "tv: wake + HDMI 3"); }
    public void GoHome() { w.Note("hw: tv home"); w.Log.Information("{Line:l}", "tv: home screen"); }
    public void Sleep() { w.Note("hw: tv sleep"); w.Log.Information("{Line:l}", "tv: sleep"); }
}

public sealed class FakeController : IController
{
    public int Mask { get; set; }
    public bool Hid { get; set; }
    public int ConnectedMask() => Mask;
    public bool HidDevicePresent(string hardwareIdPart) => Hid;

    public void TurnOn() { Mask = 1; Hid = true; }
    public void TurnOff() { Mask = 0; Hid = false; }
}

public sealed class FakeIdle : IIdle
{
    public int Seconds { get; set; } = 500;
    public int? ScreenOff { get; set; } = 600;
    public int IdleSeconds() => Seconds;
    public int? ScreenOffSeconds() => ScreenOff;
}

public sealed class FakeDesktop(FakeWorld w) : IDesktop
{
    public int MinAnimate { get; set; } = 1;
    public IReadOnlyList<string> Windows { get; set; } = ["2954186|3|-2|6|363|230", "7933818|1|356|0|1285|677"];
    public List<IReadOnlyList<string>> RestoredWindows { get; } = [];

    /// <summary>SaveWindows throws (EnumWindows failing).</summary>
    public bool SaveWindowsThrows { get; set; }

    public IReadOnlyList<string> SaveWindows() => SaveWindowsThrows ? throw new InvalidOperationException("EnumWindows failed") : Windows;
    public int RestoreWindows(IReadOnlyList<string> lines) { w.Note($"hw: restore {lines.Count} windows"); RestoredWindows.Add(lines); return lines.Count; }
    public int GetMinAnimate() => MinAnimate;
    public void SetMinAnimate(int value) { w.Note($"hw: min animate {value}"); MinAnimate = value; }
    public void WakeDisplay() => w.Note("hw: wake display");
    public void ParkCursor() => w.Note("hw: park cursor");
    public void CenterCursor() => w.Note("hw: center cursor");

    /// <summary>Where the pointer is; null: cannot be read (as before it was looked at).</summary>
    public (int X, int Y)? Pointer { get; set; }
    public bool PointerSpotGone { get; set; }
    public (int X, int Y)? PointerAt() => Pointer;
    public bool MovePointer(int x, int y)
    {
        if (PointerSpotGone) return false;
        w.Note($"hw: pointer {x},{y}");
        return true;
    }
}

/// <summary>The desktop's icons, which Windows moves as the screens change.</summary>
public sealed class FakeDesktopIcons(FakeWorld w) : Couch.Core.Desktop.IDesktopIcons
{
    public bool Arranged { get; set; }
    public Dictionary<string, (int X, int Y)> Places { get; } = [];
    public bool Throws { get; set; }

    /// <summary>Explorer moves them once more after this many goes (it goes on shuffling for a moment).</summary>
    public Action<int>? AfterPlace { get; set; }
    private int _placed;

    public Couch.Core.Desktop.DesktopIconsReading Read() => Throws ? throw new InvalidOperationException("Explorer is not there")
        : new(Arranged, [.. Places.Select(p => new Couch.Core.Desktop.DesktopIcon(p.Key, p.Value.X, p.Value.Y))]);

    public int Place(IReadOnlyList<Couch.Core.Desktop.DesktopIcon> icons)
    {
        w.Note($"hw: place {icons.Count} icons");
        foreach (var i in icons) Places[i.Id] = (i.X, i.Y);
        AfterPlace?.Invoke(++_placed);
        return icons.Count;
    }
}

public sealed class FakeFrontend(FakeWorld w) : IFrontend
{
    public bool Open { get; set; }
    public bool Window { get; set; } = true;
    public bool OpensWhenStarted { get; set; } = true;
    public int Starts { get; private set; }
    public int Closes { get; private set; }

    /// <summary>How the last process ended (null: running, or not known).</summary>
    public int? Exit { get; set; }

    public int? ExitCode() => Exit;

    /// <summary>The process ends: killed or crashed (any code but 0) or closed normally (0).</summary>
    public void Ends(int code) { Open = false; Exit = code; }

    public bool IsOpen() => Open;
    public bool HasWindow() => Open && Window;

    /// <summary>Can be started held (the Maru shell); off by default, so the older journals stay as they were.</summary>
    public bool Holdable { get; set; }
    public bool CanStartHeld => Holdable;
    public string StartHeld() { w.Note("hw: frontend start held"); Starts++; Open = true; Exit = null; return "started the Maru shell held"; }
    public void ScreensReady() => w.Note("hw: frontend screens ready");

    public string Start()
    {
        w.Note("hw: frontend start");
        Starts++;
        if (OpensWhenStarted) { Open = true; Exit = null; }
        return "started the Maru shell";
    }

    /// <summary>Close throws, as Process.Start of Steam's close link does without Steam.</summary>
    public bool CloseThrows { get; set; }

    public string Close()
    {
        w.Note("hw: frontend close");
        Closes++;
        if (CloseThrows) throw new System.ComponentModel.Win32Exception(2, "The system cannot find the file specified");
        Open = false;
        Exit = 0;
        return "asked the Maru shell to close";
    }
}

public sealed class FakeCurtain(FakeWorld w) : ICurtain
{
    public Action<string>? OnShow { get; set; }
    public void Show(string text) { w.Note("hw: curtain show " + text); OnShow?.Invoke(text); }
    /// <summary>Begin and WaitShown noted apart (else they are one Show, as before).</summary>
    public bool Split { get; set; }
    public void Begin(string text) { if (Split) w.Note("hw: curtain begin " + text); else Show(text); }
    public void WaitShown() { if (Split) w.Note("hw: curtain shown"); }
    public void Ask(string question, string detail) { w.Note($"hw: curtain ask {question}|{detail}"); OnAsk?.Invoke(detail); }
    public Action<string>? OnAsk { get; set; }
    public void Hide() => w.Note("hw: curtain hide");
    public void End() => w.Note("hw: curtain end");
    public void AudioChanged() => w.Note("hw: curtain audio changed");
}

/// <summary>
/// Windows' notification switches as two registry values (null = not there), like the real
/// WindowsDoNotDisturb: banners are off only when both are 0.
/// </summary>
public sealed class FakeDoNotDisturb(FakeWorld w) : IDoNotDisturb
{
    public int? ToastEnabled { get; set; } = 1;
    public int? GlobalToasts { get; set; }
    public bool TurnOnThrows { get; set; }
    public bool RestoreThrows { get; set; }
    public int TurnOns { get; private set; }
    public List<string> Restored { get; } = [];

    public QuietReading Read()
    {
        string saved = SavedValues.Encode([new("ToastEnabled", ToastEnabled), new("Global", GlobalToasts)]);
        bool off = ToastEnabled == 0 && GlobalToasts == 0;
        return new(saved, off, $"banners {(off ? "off" : "on")} (ToastEnabled {ToastEnabled?.ToString() ?? "-"}, Global {GlobalToasts?.ToString() ?? "-"})");
    }

    public void TurnOn()
    {
        w.Note("hw: dnd on");
        TurnOns++;
        if (TurnOnThrows) throw new UnauthorizedAccessException("registry refused");
        ToastEnabled = 0;
        GlobalToasts = 0;
    }

    public void Restore(string saved)
    {
        w.Note("hw: dnd restore " + saved);
        if (RestoreThrows) throw new UnauthorizedAccessException("registry refused");
        Restored.Add(saved);
        foreach (var (k, v) in SavedValues.Decode(saved))
        {
            if (k == "ToastEnabled") ToastEnabled = v;
            if (k == "Global") GlobalToasts = v;
        }
    }
}

/// <summary>Windows' Auto HDR switch as the registry holds it (null = not there), like WindowsAutoHdr.</summary>
public sealed class FakeAutoHdr(FakeWorld w) : IAutoHdr
{
    public int? Switch { get; set; } = 0; // off, as it was on the owner's PC on 2026-12-13
    public bool TurnOnThrows { get; set; }
    public bool RestoreThrows { get; set; }
    public int TurnOns { get; private set; }
    public List<string> Restored { get; } = [];

    public QuietReading Read() =>
        new(SavedValues.Encode([new("AutoHDREnable", Switch)]), Switch == 1, $"Auto HDR {(Switch == 1 ? "on" : "off")} (AutoHDREnable {Switch?.ToString() ?? "-"})");

    public void TurnOn()
    {
        w.Note("hw: auto hdr on");
        TurnOns++;
        if (TurnOnThrows) throw new UnauthorizedAccessException("registry refused");
        Switch = 1;
    }

    public void Restore(string saved)
    {
        w.Note("hw: auto hdr restore " + saved);
        if (RestoreThrows) throw new UnauthorizedAccessException("registry refused");
        Restored.Add(saved);
        foreach (var (k, v) in SavedValues.Decode(saved))
            if (k == "AutoHDREnable") Switch = v;
    }
}

/// <summary>Windows Update's active hours as the registry holds them; the clock's hour is LocalHour.</summary>
public sealed class FakeUpdateRestarts(FakeWorld w) : IUpdateRestarts
{
    public int? Start { get; set; } = 8;
    public int? End { get; set; } = 17;
    public int? Smart { get; set; }
    public int LocalHour { get; set; } = 20;
    public bool HoldThrows { get; set; }
    public List<(int Start, int End)> Holds { get; } = [];

    public ActiveHours Read() => new(SavedValues.Encode([new("Start", Start), new("End", End), new("Smart", Smart)]),
        Start, End, Smart == 1, LocalHour, $"active hours {Start?.ToString() ?? "-"} to {End?.ToString() ?? "-"}{(Smart == 1 ? " (automatic)" : "")}");

    public void Hold(int startHour, int endHour)
    {
        w.Note($"hw: active hours {startHour}-{endHour}");
        if (HoldThrows) throw new UnauthorizedAccessException("HKLM refused");
        Holds.Add((startHour, endHour));
        if (Smart is { } s && s != 0) Smart = 0;
        Start = startHour;
        End = endHour;
    }

    public bool RestoreThrows { get; set; }

    public void Restore(string saved)
    {
        w.Note("hw: active hours restore " + saved);
        if (RestoreThrows) throw new UnauthorizedAccessException("HKLM refused");
        foreach (var (k, v) in SavedValues.Decode(saved))
        {
            if (k == "Start") Start = v;
            if (k == "End") End = v;
            if (k == "Smart") Smart = v;
        }
    }
}

/// <summary>The shell hook, driven by the test: Flash(window) is a program asking for attention.</summary>
public sealed class FakeFlashes(FakeWorld w) : ITaskbarFlashes
{
    private Action<FlashSeen>? _handler;
    public bool Watching => _handler is not null;
    public List<nint> Stopped { get; } = [];

    // Watching only reads (a shell hook), so it is not a hardware change in the journal.
    public void Watch(Action<FlashSeen> flashed) => _handler = flashed;
    public void Unwatch() => _handler = null;
    public bool StopFlash(nint window) { w.Note($"hw: flash stop {window}"); Stopped.Add(window); return true; }

    /// <summary>A window starts flashing (nothing happens when nobody watches, as with the real hook).</summary>
    public void Flash(nint window, string describe = "Discord") => _handler?.Invoke(new FlashSeen(window, describe));
}

/// <summary>Whether Windows is asked to leave the screens on.</summary>
public sealed class FakeScreenAwake : IScreenAwake
{
    public bool Held { get; private set; }
    public bool Throws { get; set; }
    public void Hold(bool on)
    {
        if (Throws) throw new System.ComponentModel.Win32Exception(5, "Access is denied");
        Held = on;
    }
}

/// <summary>The PC's power: recorded, never real.</summary>
public sealed class FakePower(FakeWorld w) : IPower
{
    public List<string> Calls { get; } = [];
    public bool Throws { get; set; }
    public void Sleep() => Do("sleep");
    public void ShutDown() => Do("shutdown");
    public void Restart() => Do("restart");

    private void Do(string what)
    {
        w.Note("hw: power " + what);
        Calls.Add(what);
        if (Throws) throw new System.ComponentModel.Win32Exception(5, "Access is denied");
    }
}

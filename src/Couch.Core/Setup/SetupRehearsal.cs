using System.Text;
using Couch.Core.Displays;
using Couch.Core.IO;
using Couch.Core.Session;
using Couch.Core.Settings;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Couch.Core.Setup;

/// <summary>What the rehearsal found: whether the desk came back as it was, and what happened.</summary>
/// <param name="Entered">Couch mode started: the TV became the only screen and the main display.</param>
/// <param name="DeskBack">After leaving, screens, main display, sound and window animations are as before.</param>
/// <param name="Problems">What was not as expected, one plain sentence each (empty when all went well).</param>
/// <param name="Log">The session's own log lines (every change starts "dry-run: would ").</param>
public sealed record RehearsalResult(bool Entered, bool DeskBack, IReadOnlyList<string> Problems, IReadOnlyList<string> Log)
{
    public bool Passed => Entered && DeskBack;

    /// <summary>One sentence for the setup screen.</summary>
    public string Verdict => Passed
        ? "The rehearsal passed: the TV took over, and the desk came back exactly as it was."
        : "The rehearsal found a problem: " + (Problems.Count > 0 ? Problems[0] : "see the details.");
}

/// <summary>
/// "Try it on the desk" for setup's Test step: the real CouchSession enters and leaves couch
/// mode with setup's choices, on a simulated copy of this PC (the screens, sound devices and
/// window animations setup read), so nothing on the real PC is touched: no screen, sound, TV,
/// window or file. Every change the session makes is logged as a dry run ("dry-run: would ...")
/// and applied only to the simulation. Then the simulation is compared with how it started.
/// </summary>
public static class SetupRehearsal
{
    /// <param name="screens">The screens setup read (SetupRules.Screens).</param>
    /// <param name="devices">The sound devices setup read; the TV's appears when the TV is a display, if it is not listed.</param>
    /// <param name="defaultDeviceId">The desk's default sound device now.</param>
    /// <param name="minAnimate">Window animations at the desk now.</param>
    public static RehearsalResult Run(CouchSettings settings, IReadOnlyList<DetectedScreen> screens,
        IReadOnlyList<AudioDevice> devices, string? defaultDeviceId, int minAnimate = 0)
    {
        var lines = new List<string>();
        var log = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(new Collect(lines)).CreateLogger();
        // The rehearsal itself never needs the frontend or the loading screen to be real; it uses
        // the user's other choices as they are. Couch mode on "tv" is the switch setup sets up.
        var pc = new SimulatedPc(settings, screens, devices, defaultDeviceId, minAnimate, log);
        var files = new SessionFiles(@"rehearsal:\");
        var state = new JsonStateStore(pc.Files, files.State, log);
        var session = new CouchSession(settings, pc.Ports, files, state, log);

        var before = pc.Look();
        var problems = new List<string>();
        bool entered = false;
        try
        {
            session.Enter();
            var couch = pc.Look();
            bool tvOnly = string.Equals(settings.CouchDisplay, "tv", StringComparison.OrdinalIgnoreCase)
                ? couch.Active.Count == 1 && Same(couch.Active.First(), settings.TvMonitorId) && Same(couch.Primary, settings.TvMonitorId)
                : true;
            entered = state.Load().Couch && tvOnly;
            bool tvUnknown = settings.TvMonitorId.Length == 0 || !pc.Knows(settings.TvMonitorId);
            // A TV that never comes on as a screen keeps the desk as it is (StayAtDeskWhenTvMissing):
            // couch mode does not start, and an unknown TV is still the problem to name.
            if (!state.Load().Couch) problems.Add(tvUnknown && string.Equals(settings.CouchDisplay, "tv", StringComparison.OrdinalIgnoreCase)
                ? "The TV is not one of the screens Windows has seen. Choose the TV again."
                : "Couch mode did not start.");
            else if (!tvOnly) problems.Add(tvUnknown
                ? "The TV is not one of the screens Windows has seen. Choose the TV again."
                : "The TV did not become the only screen.");
            if (settings.CouchAudioDevice.Length > 0 && !pc.DefaultIsLike(settings.CouchAudioDevice))
                problems.Add("The sound did not move to the couch device.");
            session.Leave(closeFrontend: true);
        }
        catch (Exception ex)
        {
            problems.Add("The rehearsal stopped: " + ex.Message);
        }

        var after = pc.Look();
        if (!after.Active.SetEquals(before.Active)) problems.Add("The desk screens did not all come back.");
        if (!Same(after.Primary, before.Primary)) problems.Add("The main desk screen did not come back as the main display.");
        if (!Same(after.DefaultAudio ?? "", before.DefaultAudio ?? "")) problems.Add("The desk's sound did not come back.");
        if (after.MinAnimate != before.MinAnimate) problems.Add("Window animations did not come back as they were.");
        bool deskBack = after.Active.SetEquals(before.Active) && Same(after.Primary, before.Primary)
            && Same(after.DefaultAudio ?? "", before.DefaultAudio ?? "") && after.MinAnimate == before.MinAnimate;
        lines.Add($"rehearsal: before {before}; after {after}; {(deskBack ? "desk as before" : "desk NOT as before")}");
        return new RehearsalResult(entered, deskBack, problems, lines);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private sealed class Collect(List<string> lines) : ILogEventSink
    {
        public void Emit(LogEvent e) { lock (lines) lines.Add(e.RenderMessage()); }
    }
}

/// <summary>How the simulated PC looks at one moment.</summary>
internal sealed record PcLook(HashSet<string> Active, string Primary, string? DefaultAudio, int MinAnimate)
{
    public override string ToString() =>
        $"screens [{string.Join(", ", Active.Order(StringComparer.OrdinalIgnoreCase))}], main {Primary}, sound {DefaultAudio ?? "none"}, animations {MinAnimate}";
}

/// <summary>
/// This PC in memory, as setup read it: screens on outputs, the main display, sound devices,
/// window animations, a few windows, the TV, the frontend and the loading screen. Every
/// change is logged with the dry-run prefix and only changes these fields.
/// </summary>
internal sealed class SimulatedPc
{
    private const string MonitorClass = "{4d36e96e-e325-11ce-bfc1-08002be10318}";
    private readonly object _gate = new();
    private readonly ILogger _log;
    private readonly CouchSettings _s;
    private readonly List<string> _ids;
    private readonly Dictionary<string, string> _output = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _active;
    private string _primary;
    private readonly List<AudioDevice> _deskDevices;
    private readonly AudioDevice? _tvDevice;
    private string? _default, _comms;
    private int _minAnimate;
    private bool _frontendOpen;
    private DateTime _now = new(2026, 1, 1, 20, 0, 0, DateTimeKind.Utc);

    public SimulatedPc(CouchSettings s, IReadOnlyList<DetectedScreen> screens, IReadOnlyList<AudioDevice> devices, string? defaultId, int minAnimate, ILogger log)
    {
        _s = s;
        _log = log;
        _ids = screens.Select(x => x.ShortId).ToList();
        for (int i = 0; i < _ids.Count; i++) _output[_ids[i]] = $@"\\.\DISPLAY{i + 1}";
        _active = new HashSet<string>(screens.Where(x => x.InUse).Select(x => x.ShortId), StringComparer.OrdinalIgnoreCase);
        _primary = screens.FirstOrDefault(x => x.Main)?.ShortId ?? _active.FirstOrDefault() ?? "";
        _deskDevices = devices.ToList();
        if (s.CouchAudioDevice.Length > 0 && !devices.Any(d => d.Name.Contains(s.CouchAudioDevice, StringComparison.OrdinalIgnoreCase)))
            _tvDevice = new AudioDevice("{simulated-tv-sound}", s.CouchAudioDevice + " (TV sound, simulated)");
        _default = defaultId ?? devices.FirstOrDefault()?.Id;
        _comms = _default;
        _minAnimate = minAnimate;
        Files = new MemoryFiles();
        Ports = new SessionPorts(new Displays(this), new Steps(this), new Hdr(), new Audio(this), new Tv(this), new Controller(),
            new Idle(), new Desktop(this), new Frontend(this), new Curtain(this), new Clock(this), new InProcessSessionLock(log), Files);
    }

    public SessionPorts Ports { get; }
    public MemoryFiles Files { get; }

    public bool Knows(string id) => _ids.Contains(id, StringComparer.OrdinalIgnoreCase);

    public PcLook Look() { lock (_gate) return new PcLook(new HashSet<string>(_active, StringComparer.OrdinalIgnoreCase), _primary, _default, _minAnimate); }

    public bool DefaultIsLike(string part)
    {
        lock (_gate) return Devices().FirstOrDefault(d => d.Id == _default)?.Name.Contains(part, StringComparison.OrdinalIgnoreCase) == true;
    }

    private void Would(string what) => Couch.Core.Logging.LogExtensions.Line(_log, DryRun.Prefix + what);

    private bool TvIsDisplay => _active.Contains(_s.TvMonitorId);

    private List<AudioDevice> Devices() => TvIsDisplay && _tvDevice is not null ? [.. _deskDevices, _tvDevice] : _deskDevices;

    private DisplayReport Report()
    {
        lock (_gate)
        {
            var list = _ids.Select(id => new MonitorEntry($@"MONITOR\{id}\{MonitorClass}\0000", _active.Contains(id),
                _active.Contains(id) && Same(id, _primary), _output[id], _active.Contains(id) ? 3 : 0)).ToList();
            return new DisplayReport(list, _active.Count);
        }
    }

    private string Snapshot() { lock (_gate) return string.Join(',', _active) + "|" + _primary; }

    private void Apply(string snapshot)
    {
        lock (_gate)
        {
            var parts = snapshot.Split('|');
            _active = new HashSet<string>(parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries).Where(Knows), StringComparer.OrdinalIgnoreCase);
            _primary = parts.Length > 1 && _active.Contains(parts[1]) ? parts[1] : _active.FirstOrDefault() ?? "";
        }
    }

    /// <summary>An ID or an output name (\\.\DISPLAYn) to the screen's ID.</summary>
    private string? Resolve(string token)
    {
        token = token.Trim().Trim('"');
        if (Knows(token)) return _ids.First(i => Same(i, token));
        return _output.FirstOrDefault(kv => Same(kv.Value, token)).Key;
    }

    private void RunSteps(string args)
    {
        Would("change the screens: " + args);
        int space = args.IndexOf(' ');
        string verb = space < 0 ? args : args[..space], rest = space < 0 ? "" : args[(space + 1)..];
        lock (_gate)
        {
            switch (verb.ToLowerInvariant())
            {
                case "/saveconfig": Files.WriteAllText(rest.Trim('"'), Snapshot()); break;
                case "/loadconfig": if (Files.FileExists(rest.Trim('"'))) Apply(Files.ReadAllText(rest.Trim('"'))); break;
                case "/enable":
                    foreach (var t in rest.Split(' ', StringSplitOptions.RemoveEmptyEntries)) if (Resolve(t) is { } id) _active.Add(id);
                    break;
                case "/disable":
                    foreach (var t in rest.Split(' ', StringSplitOptions.RemoveEmptyEntries)) if (Resolve(t) is { } id) _active.Remove(id);
                    if (!_active.Contains(_primary)) _primary = _active.FirstOrDefault() ?? "";
                    break;
                case "/setprimary":
                    if (Resolve(rest) is { } p && _active.Contains(p)) _primary = p;
                    break;
            }
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- the ports ----

    private sealed class Displays(SimulatedPc pc) : IDisplays
    {
        public DisplayReport Read() => pc.Report();
        public byte[]? Snapshot() => Encoding.UTF8.GetBytes(pc.Snapshot());
        public uint CurrentTopology() => 4;
        public int Restore(byte[] snapshot)
        {
            pc.Would($"apply a captured screen arrangement ({snapshot.Length} bytes)");
            pc.Apply(Encoding.UTF8.GetString(snapshot));
            return 0;
        }
        public int SetTopology(uint topology)
        {
            pc.Would($"switch to Win+P preset {topology}");
            return 0;
        }
    }

    private sealed class Steps(SimulatedPc pc) : IDisplaySteps
    {
        public bool Available => true;
        public string Name => "screen steps (simulated)";
        public void Run(string arguments) => pc.RunSteps(arguments);
    }

    private sealed class Hdr : IHdr
    {
        public IReadOnlyList<HdrScreen> Read() => [];
        public string Refresh(int holdMilliseconds) => "no screen has HDR on (simulated)";
    }

    private sealed class Audio(SimulatedPc pc) : IAudio
    {
        public string? DefaultPlaybackId() { lock (pc._gate) return pc._default; }
        public IReadOnlyList<AudioDevice> PlaybackDevices() { lock (pc._gate) return pc.Devices().ToArray(); }
        public void SetDefault(string id) { pc.Would($"make {id} the default sound device"); lock (pc._gate) pc._default = id; }
        public string? DefaultCommunicationsId() { lock (pc._gate) return pc._comms; }
        public void SetDefaultCommunications(string id) { pc.Would($"make {id} the default communications device"); lock (pc._gate) pc._comms = id; }
    }

    private sealed class Tv(SimulatedPc pc) : ITv
    {
        public void WakeAndShowPc() => pc.Would("wake the TV and switch it to the PC's input");
        public void GoHome() => pc.Would("send the TV to its home screen");
        public void Sleep() => pc.Would("put the TV to sleep");
    }

    private sealed class Controller : IController
    {
        public int ConnectedMask() => 1;
        public bool HidDevicePresent(string hardwareIdPart) => true;
    }

    private sealed class Idle : IIdle
    {
        public int IdleSeconds() => 600;
        public int? ScreenOffSeconds() => null;
    }

    private sealed class Desktop(SimulatedPc pc) : IDesktop
    {
        private static readonly string[] Windows = ["0x1|normal|0|0|1280|720", "0x2|maximized|0|0|2560|1400", "0x3|normal|100|100|900|700"];
        public IReadOnlyList<string> SaveWindows() => Windows;
        public int RestoreWindows(IReadOnlyList<string> lines) { pc.Would($"put {lines.Count} windows back"); return lines.Count; }
        public int GetMinAnimate() { lock (pc._gate) return pc._minAnimate; }
        public void SetMinAnimate(int value) { pc.Would($"set window animations to {value}"); lock (pc._gate) pc._minAnimate = value; }
        public void WakeDisplay() => pc.Would("nudge the mouse to wake the screens");
        public void ParkCursor() => pc.Would("park the mouse pointer in the corner");
        public void CenterCursor() => pc.Would("centre the mouse pointer");
    }

    private sealed class Frontend(SimulatedPc pc) : IFrontend
    {
        public bool IsOpen() { lock (pc._gate) return pc._frontendOpen; }
        public bool HasWindow() => IsOpen();
        public string Start() { lock (pc._gate) pc._frontendOpen = true; return DryRun.Prefix + "start the frontend"; }
        public string Close() { lock (pc._gate) pc._frontendOpen = false; return DryRun.Prefix + "ask the frontend to close"; }
    }

    private sealed class Curtain(SimulatedPc pc) : ICurtain
    {
        public void Show(string text) => pc.Would($"show the loading screen \"{text}\"");
        public void Hide() { }
        public void End() => pc.Would("end the loading screen");
        public void AudioChanged() { }
    }

    private sealed class Clock(SimulatedPc pc) : IClock
    {
        public DateTime UtcNow { get { lock (pc._gate) return pc._now; } }
        public DateTime BootTimeUtc => new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        public void Sleep(TimeSpan duration) { lock (pc._gate) pc._now += duration; }
    }
}

/// <summary>Files in memory only (the rehearsal's state.json, layouts and window list).</summary>
internal sealed class MemoryFiles : IFileSystem
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    public bool FileExists(string path) { lock (_files) return _files.ContainsKey(path); }
    public string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));
    public void WriteAllText(string path, string contents) => WriteAllBytes(path, Encoding.UTF8.GetBytes(contents));
    public byte[] ReadAllBytes(string path) { lock (_files) return _files.TryGetValue(path, out var b) ? b : throw new FileNotFoundException(path); }
    public void WriteAllBytes(string path, byte[] contents) { lock (_files) _files[path] = contents; }
    public void Delete(string path) { lock (_files) _files.Remove(path); }
    public void CreateDirectory(string path) { }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Couch.Core.Displays;
using Couch.Core.IO;
using Couch.Core.Session;
using Couch.Platform.Windows.Audio;
using Couch.Platform.Windows.Displays;
using Couch.Platform.Windows.Input;
using Couch.Tv.AndroidTv;

namespace Couch.Shell.Pages.Setup;

/// <summary>
/// What first-run setup reads about this PC. Every member only reads: setup never changes a
/// screen, the sound, the controller or the TV. There is deliberately no way to do so here.
/// </summary>
public interface ISetupProbe
{
    DisplayReport ReadDisplays();
    IReadOnlyList<AudioDevice> PlaybackDevices();
    string? DefaultPlaybackId();

    /// <summary>Bit mask of connected XInput slots.</summary>
    int ControllerMask();

    /// <summary>Is a working controller with this hardware ID part present?</summary>
    bool ControllerPresent(string hardwareIdPart);

    /// <summary>The TV address Maru saved, or "".</summary>
    string TvAddress();

    /// <summary>The address of the LG TV paired with (lg-tv.json), or "".</summary>
    string LgPairedAddress() => "";

    bool FileExists(string path);

    /// <summary>The name each screen gives itself (its EDID), by short monitor ID. Read only.</summary>
    IReadOnlyDictionary<string, string> MonitorNames() => new Dictionary<string, string>();

    /// <summary>The left edge of each output in use (\\.\DISPLAY1), to tell screens with the same name apart.</summary>
    IReadOnlyDictionary<string, int> OutputLefts() => new Dictionary<string, int>();

    /// <summary>Window min/max animations now: 1 on, 0 off, -1 unknown. Read only (the rehearsal starts from it).</summary>
    int WindowAnimations() => -1;

    /// <summary>Is adb.exe found for this setting, the way the TV connection finds it (the path, else on PATH)?</summary>
    bool AdbFound(string configuredPath) => FileExists(configuredPath);
}

/// <summary>
/// A made-up PC for setup, so every step can be walked at the desk without the TV and without
/// reading this PC. "owner" is a
/// two-monitor desk: LG main, AOC beside it, the Hisense TV as a ghost entry, its HDMI sound only
/// once the TV is on, the tools in place. "new" is somebody else's PC: a Samsung TV, one Dell
/// screen, and no adb.exe, so setup's missing-tool row shows.
/// </summary>
public sealed class SimulatedSetupProbe(bool newPc = false) : ISetupProbe
{
    public const string Switch = "--simulate-pc";
    private const string Class = @"{4d36e96e-e325-11ce-bfc1-08002be10318}";
    private static MonitorEntry M(string id, bool active, bool primary, string output) =>
        new($@"MONITOR\{id}\{Class}\0001", active, primary, output, active ? 3 : 0);

    public bool NewPc => newPc;

    /// <summary>The probe a --simulate-pc argument asks for, or null.</summary>
    public static SimulatedSetupProbe? FromArgs(IReadOnlyList<string> args)
    {
        int i = args.ToList().FindIndex(a => string.Equals(a, Switch, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return null;
        string kind = i + 1 < args.Count ? args[i + 1] : "owner";
        return new SimulatedSetupProbe(string.Equals(kind, "new", StringComparison.OrdinalIgnoreCase));
    }

    public DisplayReport ReadDisplays() => newPc
        ? new([M("DEL41A9", true, true, @"\\.\DISPLAY1"), M("SAM7066", false, false, @"\\.\DISPLAY2")], 1)
        : new([M("GSM5CE9", true, true, @"\\.\DISPLAY1"), M("AOC2590", true, false, @"\\.\DISPLAY2"), M("HEC002F", false, false, @"\\.\DISPLAY3")], 2);
    public IReadOnlyList<AudioDevice> PlaybackDevices() => newPc
        ? [new("{sim-speakers}", "Speakers (Realtek(R) Audio)"), new("{sim-samsung}", "SAMSUNG (NVIDIA High Definition Audio)")]
        : [new("{sim-speakers}", "Speakers (Realtek(R) Audio)"), new("{sim-lg}", "LG ULTRAGEAR+ (NVIDIA High Definition Audio)")];
    public string? DefaultPlaybackId() => "{sim-speakers}";
    public int ControllerMask() => 1;
    public bool ControllerPresent(string hardwareIdPart) => true;
    public string TvAddress() => "";
    public bool FileExists(string path) => !newPc;
    public IReadOnlyDictionary<string, string> MonitorNames() => newPc
        ? new Dictionary<string, string> { ["DEL41A9"] = "DELL U2720Q", ["SAM7066"] = "SAMSUNG" }
        : new Dictionary<string, string> { ["GSM5CE9"] = "LG ULTRAGEAR", ["AOC2590"] = "AOC 2590G4", ["HEC002F"] = "HISENSE" };
    public int WindowAnimations() => 0;
}

/// <summary>The names people see for this PC's screens, from what a probe reads.</summary>
public static class ProbeScreens
{
    public static IReadOnlyDictionary<string, string> Names(ISetupProbe probe) =>
        Names(Couch.Core.Setup.SetupRules.Screens(probe.ReadDisplays()), probe);

    public static IReadOnlyDictionary<string, string> Names(IReadOnlyList<Couch.Core.Setup.DetectedScreen> screens, ISetupProbe probe)
    {
        var edid = probe.MonitorNames();
        var lefts = probe.OutputLefts();
        return ScreenNames.Friendly(screens.Select(s => new ScreenFacts(s.ShortId, edid.GetValueOrDefault(s.ShortId), s.Main,
            s.Output.Length > 0 && lefts.TryGetValue(s.Output, out int x) ? x : null)).ToArray());
    }
}

/// <summary>Knows nothing (no screens, no devices): the fallback where Windows cannot be read.</summary>
public sealed class EmptySetupProbe : ISetupProbe
{
    public DisplayReport ReadDisplays() => new([], 0);
    public IReadOnlyList<AudioDevice> PlaybackDevices() => [];
    public string? DefaultPlaybackId() => null;
    public int ControllerMask() => 0;
    public bool ControllerPresent(string hardwareIdPart) => false;
    public string TvAddress() => "";
    public bool FileExists(string path) => false;
}

/// <summary>The real PC, through Platform.Windows' read-only calls.</summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class WindowsSetupProbe(IAppPaths paths) : ISetupProbe
{
    // The audio class can also switch devices; setup only ever calls its two read methods.
    private readonly WindowsAudio _audio = new();
    private readonly WindowsController _controller = new();

    public DisplayReport ReadDisplays() => new WindowsDisplayReader().Read();
    public IReadOnlyList<AudioDevice> PlaybackDevices() => _audio.PlaybackDevices();
    public string? DefaultPlaybackId() => _audio.DefaultPlaybackId();
    public int ControllerMask() => _controller.ConnectedMask();
    public bool ControllerPresent(string hardwareIdPart) => _controller.HidDevicePresent(hardwareIdPart);
    public string TvAddress() => Store(paths).Read().Address;
    public string LgPairedAddress() => LgStore(paths).Read()?.Address ?? "";

    /// <summary>The LG pairing (lg-tv.json), which pairing in setup writes.</summary>
    public static Couch.Tv.WebOs.WebOsPairingStore LgStore(IAppPaths paths) =>
        new(new PhysicalFileSystem(), Path.Combine(paths.DataDirectory, "lg-tv.json"));
    public bool FileExists(string path) => File.Exists(Environment.ExpandEnvironmentVariables(path));
    public IReadOnlyDictionary<string, string> MonitorNames() => WindowsMonitorNames.Read();
    public IReadOnlyDictionary<string, int> OutputLefts() => WindowsDisplayReader.Lefts();
    public int WindowAnimations() => new Couch.Platform.Windows.Desktop.WindowsDesktop().GetMinAnimate();
    public bool AdbFound(string configuredPath) => new Couch.Tv.AndroidTv.AdbProcess(configuredPath).Path is not null;

    /// <summary>Maru's tv-address.txt.</summary>
    public static TvAddressStore Store(IAppPaths paths) => new(new PhysicalFileSystem(),
        Path.Combine(paths.DataDirectory, "tv-address.txt"));
}

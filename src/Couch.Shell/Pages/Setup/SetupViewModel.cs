using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Core.Setup;
using Couch.Shell.Pages.Settings;

namespace Couch.Shell.Pages.Setup;

public enum SetupStep { Welcome, TvScreen, DeskScreens, MainDesk, Tv, Sound, Controller, TestSwitch, Done }

/// <summary>
/// The four stages setup shows: the
/// screens, the TV, sound and the controller, then test and save. Welcome comes before them.
/// </summary>
public enum SetupStage { Welcome, Screens, Tv, SoundAndController, Finish }

/// <summary>Which stage each step belongs to, and the stages' names.</summary>
public static class SetupStages
{
    /// <summary>The four stages after Welcome, in order.</summary>
    public static IReadOnlyList<SetupStage> Shown { get; } = [SetupStage.Screens, SetupStage.Tv, SetupStage.SoundAndController, SetupStage.Finish];

    public static SetupStage Of(SetupStep step) => step switch
    {
        SetupStep.Welcome => SetupStage.Welcome,
        SetupStep.TvScreen or SetupStep.DeskScreens or SetupStep.MainDesk => SetupStage.Screens,
        SetupStep.Tv => SetupStage.Tv,
        SetupStep.Sound or SetupStep.Controller => SetupStage.SoundAndController,
        _ => SetupStage.Finish,
    };

    public static string Name(SetupStage stage) => stage switch
    {
        SetupStage.Welcome => "Welcome",
        SetupStage.Screens => "Your screens",
        SetupStage.Tv => "Your TV",
        SetupStage.SoundAndController => "Sound and controller",
        _ => "Test and finish",
    };

    /// <summary>The steps of one stage, in order.</summary>
    public static IReadOnlyList<SetupStep> Steps(SetupStage stage) => Enum.GetValues<SetupStep>().Where(s => Of(s) == stage).ToArray();

    /// <summary>"Step 1 of 4 · Your screens" over a step's title; null on Welcome.</summary>
    public static string? Eyebrow(SetupStep step)
    {
        var stage = Of(step);
        if (stage == SetupStage.Welcome) return null;
        return $"Step {Shown.ToList().IndexOf(stage) + 1} of {Shown.Count} · {Name(stage)}";
    }
}

/// <summary>One option on a setup step: what is saved, the words shown, and a short note.</summary>
public sealed record SetupOption(string Value, string Label, string Note = "");

/// <summary>
/// First-run setup's logic, without Avalonia. It reads this PC once through ISetupProbe (read
/// only), keeps the choices, and builds the settings to save at the end. Nothing changes on
/// the PC until Save, and Save only writes settings.json (and tv-address.txt if the address
/// changed). Every step that would touch hardware is a written preview.
/// </summary>
public sealed class SetupViewModel
{
    private readonly ISetupProbe _probe;
    private readonly Func<CouchSettings, string> _wakeCommand;
    private readonly List<string> _desk;

    /// <param name="autostart">Start with Windows for the installed Maru; null leaves it out of setup.</param>
    public SetupViewModel(CouchSettings current, ISetupProbe probe, Func<CouchSettings, string> wakeCommand, Couch.Core.Install.Autostart? autostart = null)
    {
        _autostart = autostart;
        StartWithWindows = _startsNow = autostart?.IsOn == true;
        Original = SettingsCatalog.Clone(current);
        _probe = probe;
        _wakeCommand = wakeCommand;
        Read();
        OriginalTvAddress = probe.TvAddress();
        _androidAddress = _savedAndroidAddress = OriginalTvAddress;

        // The built-in values are the PC Maru was first built on. With its TV still in the settings
        // and not among these screens, nobody has chosen anything here yet: what this PC does not
        // have is then left unchosen instead of shown as the person's own choice.
        var builtIn = new CouchSettings();
        _nothingChosenYet = Screens.Count > 0 && Same(current.TvMonitorId, builtIn.TvMonitorId) && !Screens.Any(s => Same(s.ShortId, current.TvMonitorId));

        TvId = SetupRules.SuggestTv(Screens, current.TvMonitorId, current.DeskMonitorIds);
        if (TvId.Length == 0 && !_nothingChosenYet) TvId = current.TvMonitorId;
        _desk = SetupRules.SuggestDesk(Screens, TvId, current.DeskMonitorIds).ToList();
        if (_desk.Count == 0 && !_nothingChosenYet) _desk.AddRange(current.DeskMonitorIds);
        MainDesk = SetupRules.DetectMainDesk(Screens, _desk);
        TvControl = current.TvControl;
        TvBrand = current.TvBrand;
        TvHdmiPort = current.TvHdmiPort;
        LgHdmiPort = SetupRules.LgHdmi(current.TvWebOsInputId);
        LgPairedAddress = probe.LgPairedAddress();
        _lgAddress = LgPairedAddress;
        AudioDevice = _nothingChosenYet && Same(current.CouchAudioDevice, builtIn.CouchAudioDevice) && !HasDevice(current.CouchAudioDevice)
            ? "" : current.CouchAudioDevice;
        _soundPicked = AudioDevice.Length > 0;
        Suggest();
        _controllerOffered = _nothingChosenYet && Same(current.ControllerHardwareId, builtIn.ControllerHardwareId) && !probe.ControllerPresent(current.ControllerHardwareId)
            ? "" : current.ControllerHardwareId;
        ControllerId = _controllerOffered;
    }

    private readonly Couch.Core.Install.Autostart? _autostart;
    private bool _startsNow;

    /// <summary>The switch is offered: there is an installed Maru for Windows to start.</summary>
    public bool OffersStartWithWindows => _autostart is not null;

    /// <summary>Chosen to start with Windows: as it is now until switched, so off on a new PC. Registered by Save.</summary>
    public bool StartWithWindows { get; private set; }

    public void SetStartWithWindows(bool on) { StartWithWindows = on; Saved = false; }

    private readonly bool _nothingChosenYet;

    // Picked by the person: no longer follows the TV chosen (Suggest).
    private bool _brandPicked, _soundPicked;

    /// <summary>The TV's own sound, by its name (SetupRules.SuggestTvSound); "" when not known. New PCs only.</summary>
    private string _tvSound = "";

    /// <summary>
    /// On a new PC, the kind of TV and its sound follow the TV chosen until the person picks them,
    /// so the usual answer is already ticked on each step.
    /// </summary>
    private void Suggest()
    {
        if (!_nothingChosenYet) return;
        var names = _probe.MonitorNames();
        string? tv = names.GetValueOrDefault(TvId);
        if (!_brandPicked)
        {
            string brand = SetupRules.SuggestTvBrand(TvId, tv);
            TvControl = !Same(brand, "none");
            TvBrand = brand;
        }
        _tvSound = SetupRules.SuggestTvSound(tv, Screens.Where(s => !Same(s.ShortId, TvId)).Select(s => names.GetValueOrDefault(s.ShortId, "")));
        if (!_soundPicked) AudioDevice = _tvSound;
    }

    /// <summary>The controller the settings name, or "" when it is only the built-in one and not on this PC.</summary>
    private readonly string _controllerOffered;

    // One address each: an LG's is kept by pairing (lg-tv.json), the Android TV's in tv-address.txt.
    private string _androidAddress;
    private string _savedAndroidAddress;
    private string _lgAddress;

    private bool HasDevice(string namePart) => Devices.Any(d => d.Name.Contains(namePart, StringComparison.OrdinalIgnoreCase));

    public CouchSettings Original { get; }
    public string OriginalTvAddress { get; }

    public IReadOnlyList<SetupStep> Steps { get; } = Enum.GetValues<SetupStep>();
    public int Index { get; private set; }
    public SetupStep Step => Steps[Index];
    public bool IsFirst => Index == 0;
    public bool IsLast => Index == Steps.Count - 1;

    // ---- what was read (once, and again on Refresh) ----

    public IReadOnlyList<DetectedScreen> Screens { get; private set; } = [];

    /// <summary>What each screen is called on screen, by short ID (the IDs are never shown).</summary>
    public IReadOnlyDictionary<string, string> ScreenNames { get; private set; } = new Dictionary<string, string>();

    public string ScreenName(string shortId) => Couch.Core.Displays.ScreenNames.For(shortId, ScreenNames);
    public IReadOnlyList<AudioDevice> Devices { get; private set; } = [];
    public string? DefaultDeviceId { get; private set; }
    public int ControllerMask { get; private set; }

    /// <summary>Reads the PC again (screens, sound devices, controllers). Read only. A screen not chosen yet is suggested again.</summary>
    public void Refresh()
    {
        Read();
        // Picked while it was the only one listed: no choice at all. With the TV here now, keeping
        // it made the monitor the TV and the TV the desk, and neither was asked again (Skips).
        if (_pickedAlone is { } alone && Screens.Count > 1)
        {
            if (Same(TvId, alone)) TvId = "";
            _pickedAlone = _takenForTv = null;
        }
        if (TvId.Length == 0) TvId = SetupRules.SuggestTv(Screens, "", _desk);
        Suggest();
        if (_desk.Count > 0) return;
        _desk.AddRange(SetupRules.SuggestDesk(Screens, TvId, []));
        MainDesk = SetupRules.DetectMainDesk(Screens, _desk);
    }

    private void Read()
    {
        Screens = SetupRules.Screens(_probe.ReadDisplays());
        ScreenNames = ProbeScreens.Names(Screens, _probe);
        Devices = _probe.PlaybackDevices();
        DefaultDeviceId = _probe.DefaultPlaybackId();
        ControllerMask = _probe.ControllerMask();
    }

    // ---- the choices ----

    public string TvId { get; private set; }
    public IReadOnlyList<string> DeskIds => _desk;
    public string MainDesk { get; private set; }
    public bool TvControl { get; private set; }
    public string TvBrand { get; private set; }
    public int TvHdmiPort { get; private set; }

    /// <summary>The LG's input (TvWebOsInputId as a number); TvHdmiPort is the Android TV's.</summary>
    public int LgHdmiPort { get; private set; }

    /// <summary>The address of the chosen kind of TV (an LG and an Android TV each keep their own), or "".</summary>
    public string TvAddress
    {
        get => IsLg ? _lgAddress : _androidAddress;
        private set { if (IsLg) _lgAddress = value; else _androidAddress = value; }
    }

    /// <summary>The address of the LG TV Maru is paired with (lg-tv.json), or "".</summary>
    public string LgPairedAddress { get; private set; }

    public bool IsLg => TvControl && Same(TvBrand, "lg");

    /// <summary>An LG chosen and paired at the address shown.</summary>
    public bool LgPaired => IsLg && LgPairedAddress.Length > 0 && Same(Host(TvAddress), LgPairedAddress);

    /// <summary>Pairing worked: the LG at this address is paired.</summary>
    public void MarkLgPaired(string address)
    {
        LgPairedAddress = Host(address);
        if (_lgAddress.Length == 0) _lgAddress = LgPairedAddress;
    }

    private static string Host(string address) => address.Trim().Split(':')[0];
    public string AudioDevice { get; private set; }
    public string ControllerId { get; private set; }

    /// <summary>Everything chosen is saved. A choice changed afterwards is to be saved again.</summary>
    public bool Saved { get; private set; }
    public string SaveMessage { get; private set; } = "";

    /// <summary>What writing the setup-done mark said, for the log ("" before Save).</summary>
    public string MarkLine { get; private set; } = "";

    private string? _takenForTv;
    private bool _mainTakenForTv;

    /// <summary>The screen picked as the TV while Windows listed no other (Refresh).</summary>
    private string? _pickedAlone;

    public void SetTv(string id)
    {
        Saved = false;
        // A desk screen taken for the TV by mistake is a desk screen again once another is chosen.
        if (_takenForTv is { } back && !Same(back, id))
        {
            if (!IsDesk(back)) _desk.Add(back);
            if (_mainTakenForTv) MainDesk = back; // and the main one again
            _mainTakenForTv = false;
        }
        if (IsDesk(id)) (_takenForTv, _mainTakenForTv) = (id, Same(MainDesk, id));
        else if (!Same(id, _takenForTv ?? "")) _takenForTv = null;
        if (Screens.Count == 1 && !Same(TvId, id)) _pickedAlone = id;
        TvId = id;
        _desk.RemoveAll(d => Same(d, id));
        // The only other screen is the desk: DeskScreens is not asked then (Skips), so it is taken here.
        if (_desk.Count == 0 && Screens.Where(s => !Same(s.ShortId, id)).ToArray() is [var other]) _desk.Add(other.ShortId);
        if (!IsDesk(MainDesk)) MainDesk = SetupRules.DetectMainDesk(Screens, _desk);
        Suggest();
    }

    public void ToggleDesk(string id)
    {
        if (Same(id, TvId)) return;
        Saved = false;
        if (_desk.RemoveAll(d => Same(d, id)) == 0) _desk.Add(id);
        if (!_desk.Any(d => Same(d, MainDesk))) MainDesk = SetupRules.DetectMainDesk(Screens, _desk);
    }

    public bool IsDesk(string id) => _desk.Any(d => Same(d, id));

    public void SetMainDesk(string id) { if (IsDesk(id)) { MainDesk = id; Saved = false; } }

    public void SetTvBrand(string brand)
    {
        Saved = false;
        _brandPicked = true;
        TvBrand = brand;
        TvControl = !Same(brand, "none");
        if (_lgAddress.Length == 0) _lgAddress = LgPairedAddress;
    }

    public void SetHdmiPort(int port)
    {
        Saved = false;
        if (IsLg) LgHdmiPort = Math.Clamp(port, 1, 4);
        else TvHdmiPort = SettingsCatalog.Get(nameof(CouchSettings.TvHdmiPort)).Clamp(port);
    }

    /// <summary>The HDMI input shown on the TV step for the chosen brand.</summary>
    public int HdmiPort => IsLg ? LgHdmiPort : TvHdmiPort;

    /// <summary>Takes the address typed on the TV step. Returns why it cannot be used, or null.</summary>
    public string? SetTvAddress(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) { TvAddress = ""; Saved = false; return null; }
        var (ok, address, problem) = SetupRules.ParseTvAddress(text);
        if (!ok) return problem;
        TvAddress = address;
        Saved = false;
        return null;
    }

    public void SetAudioDevice(string name) { AudioDevice = name; _soundPicked = true; Saved = false; }
    public void SetController(string id) { ControllerId = id; Saved = false; }

    // ---- options for each step ----

    public IReadOnlyList<SetupOption> ScreenOptions => Screens.Select(s => new SetupOption(s.ShortId, ScreenName(s.ShortId), ScreenNote(s))).ToArray();

    public IReadOnlyList<SetupOption> MainDeskOptions =>
        _desk.Select(d => new SetupOption(d, ScreenName(d), Screens.FirstOrDefault(s => Same(s.ShortId, d))?.Main == true ? "Main display now" : "")).ToArray();

    public IReadOnlyList<SetupOption> SoundOptions
    {
        get
        {
            // A device the choice (or the TV) names in part ("SAMSUNG") carries that part, so it is the
            // one ticked while it is connected, and what is saved still finds it on another port.
            string Value(AudioDevice d) => new[] { AudioDevice, _tvSound }.FirstOrDefault(part =>
                part.Length > 0 && Devices.FirstOrDefault(x => x.Name.Contains(part, StringComparison.OrdinalIgnoreCase)) == d) ?? d.Name;
            var list = Devices.Select(d => new SetupOption(Value(d), SwitchPreview.DeviceName(d.Name), d.Id == DefaultDeviceId ? "In use now" : "")).ToList();
            foreach (var away in new[] { AudioDevice, _tvSound }.Where(d => d.Length > 0 && !HasDevice(d)).Distinct(StringComparer.OrdinalIgnoreCase))
                list.Insert(0, new SetupOption(away, SwitchPreview.DeviceName(away), "Appears when the TV is on"));
            list.Add(new SetupOption("", "Don't switch the sound"));
            return list;
        }
    }

    public IReadOnlyList<SetupOption> ControllerOptions
    {
        get
        {
            var list = new List<SetupOption>();
            if (_controllerOffered.Length > 0)
                list.Add(new SetupOption(_controllerOffered, "Only this controller",
                    $"{ControllerName(_controllerOffered)}, {(_probe.ControllerPresent(_controllerOffered) ? "connected now" : "not connected now")}"));
            list.Add(new SetupOption("", "Any controller", "Xbox, PlayStation or Switch Pro"));
            return list;
        }
    }

    /// <summary>
    /// A controller's hardware id as people call it: Microsoft's vendor id (045E) is an Xbox
    /// controller; anything else is "the chosen controller". The id itself stays in the settings.
    /// </summary>
    public static string ControllerName(string hardwareId) =>
        hardwareId.Contains("VID_045E", StringComparison.OrdinalIgnoreCase) ? "Xbox controller" : "chosen controller";

    /// <summary>Read-only facts about the controllers, for the controller step.</summary>
    public IReadOnlyList<string> ControllerFacts
    {
        get
        {
            int count = System.Numerics.BitOperations.PopCount((uint)ControllerMask);
            return
            [
                count switch
                {
                    0 => "No controller is connected right now. Switch one on and choose Check again.",
                    1 => "One controller is connected now.",
                    _ => $"{count} controllers are connected now.",
                },
            ];
        }
    }

    // ---- moving through the steps ----

    /// <summary>Why the current step cannot go on yet, or null.</summary>
    public string? Problem => Step switch
    {
        SetupStep.TvScreen when OnlyOneScreen => OneScreen,
        SetupStep.TvScreen when TvId.Length == 0 => Screens.Count == 0 ? "No screens were found. Turn the TV on, then choose Check again." : "Choose which screen is the TV.",
        SetupStep.DeskScreens when _desk.Count == 0 => "Choose at least one desk screen.",
        SetupStep.MainDesk when MainDesk.Length == 0 => "Choose the main desk screen.",
        _ => null,
    };

    /// <summary>Windows lists one screen, and it cannot be both the TV and the desk (a TV chosen earlier may be away).</summary>
    public bool OnlyOneScreen => Screens.Count == 1 && (TvId.Length == 0 || Same(TvId, Screens[0].ShortId));

    /// <summary>What to do when Windows lists one screen: usually the TV is off or its cable is not in.</summary>
    public const string OneScreen = $"{Couch.Core.Brand.AppName} needs the TV and a desk screen, and only one screen was found. Check that the TV is on and its HDMI cable is in this PC, then choose Check again.";

    /// <summary>
    /// A step with only one possible answer, already taken: which screens are the desk when there
    /// is one besides the TV, and which of them is the main one when one is chosen. The Save step
    /// still lists both.
    /// </summary>
    public bool Skips(SetupStep step) => step switch
    {
        SetupStep.DeskScreens => Screens.Where(s => !Same(s.ShortId, TvId)).ToArray() is [var only] && _desk.Count == 1 && Same(_desk[0], only.ShortId),
        SetupStep.MainDesk => _desk.Count == 1 && Same(_desk[0], MainDesk),
        _ => false,
    };

    public bool Next()
    {
        if (IsLast || Problem is not null) return false;
        do Index++; while (Skips(Step));
        Rehearsal = null;
        return true;
    }

    public bool Back()
    {
        if (IsFirst) return false;
        do Index--; while (Skips(Step));
        Rehearsal = null;
        return true;
    }

    public void GoTo(SetupStep step)
    {
        Index = Steps.ToList().IndexOf(step);
        Rehearsal = null;
    }

    // ---- the Test step: missing tools, and a rehearsal on the desk ----

    /// <summary>adb.exe, if these choices need it and this PC does not have it (read only).</summary>
    public IReadOnlyList<MissingTool> MissingTools => SetupRules.MissingTools(Result, _probe.FileExists, _probe.AdbFound);

    /// <summary>
    /// adb.exe that setup downloaded because the person chose to (the one thing setup puts on the
    /// PC before Save). Saved as AdbPath with the other choices; null until then.
    /// </summary>
    public string? DownloadedAdb { get; private set; }

    /// <summary>The download finished: use this adb.exe (in the setting's form, %LOCALAPPDATA%\…).</summary>
    public void UseDownloadedAdb(string path) { DownloadedAdb = path; Saved = false; }

    /// <summary>The last "Try it on the desk", or null (cleared when the step changes, so it always matches the choices).</summary>
    public RehearsalResult? Rehearsal { get; private set; }

    /// <summary>
    /// "Try it on the desk": the real session enters and leaves couch mode with these choices on
    /// a simulated copy of this PC (SetupRehearsal). Nothing on the PC changes.
    /// </summary>
    public RehearsalResult Rehearse()
    {
        int animations = _probe.WindowAnimations();
        Rehearsal = SetupRehearsal.Run(Result, Screens, Devices, DefaultDeviceId, animations < 0 ? 0 : animations);
        return Rehearsal;
    }

    /// <summary>The rehearsal's changes in order, without the dry-run prefix ("wake the TV and switch it to the PC's input").</summary>
    public IReadOnlyList<string> RehearsalSteps =>
        Rehearsal is null ? [] : Rehearsal.Log.Where(l => l.StartsWith(DryRun.Prefix, StringComparison.Ordinal))
            .Select(l => char.ToUpperInvariant(l[DryRun.Prefix.Length]) + l[(DryRun.Prefix.Length + 1)..]).ToArray();

    // ---- the result ----

    /// <summary>The settings setup would save.</summary>
    public CouchSettings Result => On(Original);

    /// <summary>Setup's choices made to <paramref name="s"/>; every other setting as it has it.</summary>
    private CouchSettings On(CouchSettings s)
    {
        {
            // Against what s has: the file may hold another TV or input saved a moment ago.
            bool moved = TvHdmiPort != s.TvHdmiPort || !string.Equals(TvId, s.TvMonitorId, StringComparison.OrdinalIgnoreCase);
            s = SettingsCatalog.With(s, nameof(CouchSettings.TvMonitorId), TvId);
            s = SettingsCatalog.With(s, nameof(CouchSettings.DeskMonitorIds), SetupRules.MainFirst(_desk, MainDesk));
            s = SettingsCatalog.With(s, nameof(CouchSettings.TvBrand), TvBrand);
            s = SettingsCatalog.With(s, nameof(CouchSettings.TvControl), TvControl);
            s = SettingsCatalog.With(s, nameof(CouchSettings.TvHdmiPort), TvHdmiPort);
            s = SetupRules.WithInputCommandFor(s, changed: moved);
            if (IsLg) s = SettingsCatalog.With(s, nameof(CouchSettings.TvWebOsInputId), SetupRules.LgInputId(LgHdmiPort));
            s = SettingsCatalog.With(s, nameof(CouchSettings.CouchAudioDevice), AudioDevice);
            s = SettingsCatalog.With(s, nameof(CouchSettings.ControllerHardwareId), ControllerId);
            if (DownloadedAdb is { } adb) s = SettingsCatalog.With(s, nameof(CouchSettings.AdbPath), adb);
            return s;
        }
    }

    /// <summary>Each change, in words, for the last step.</summary>
    public IReadOnlyList<string> Changes
    {
        get
        {
            var result = Result;
            var lines = SettingsCatalog.Differences(Original, result)
                .Select(d => $"{d.Label}: {d.Format(d.Get(Original), ScreenNames)} → {d.Format(d.Get(result), ScreenNames)}")
                .ToList();
            if (!IsLg && TvAddress != _savedAndroidAddress)
                lines.Add($"TV address: {(_savedAndroidAddress.Length == 0 ? "Not set" : SetupRules.ShowAddress(_savedAndroidAddress))} → {(TvAddress.Length == 0 ? "Not set" : SetupRules.ShowAddress(TvAddress))}");
            if (StartWithWindows != _startsNow)
                lines.Add($"{Couch.Core.Install.Autostart.Title}: {OnOff(_startsNow)} → {OnOff(StartWithWindows)}");
            return lines;
        }
    }

    private static string OnOff(bool on) => on ? "On" : "Off";

    // An LG that is not paired yet cannot be woken, whatever address is typed.
    private PreviewFacts Facts(CouchSettings s) => new(Screens, Devices, DefaultDeviceId, IsLg && !LgPaired ? "" : TvAddress, _wakeCommand(s), ScreenNames);

    /// <summary>The test step: what a person would notice, one plain line each.</summary>
    public IReadOnlyList<string> Checklist { get { var s = Result; return SwitchPreview.Checklist(s, Facts(s)); } }

    /// <summary>The Save step: every choice made, as a label and its value in words.</summary>
    public IReadOnlyList<(string Label, string Value)> Summary
    {
        get
        {
            var list = new List<(string, string)>
            {
                ("TV", TvId.Length == 0 ? "Not chosen" : ScreenName(TvId)),
                ("Desk screens", _desk.Count == 0 ? "None" : string.Join(" and ", SetupRules.MainFirst(_desk, MainDesk).Select(ScreenName))),
                ("Main desk screen", MainDesk.Length == 0 ? "Not chosen" : ScreenName(MainDesk)),
            };
            if (TvControl && !Same(TvBrand, "none"))
            {
                list.Add(("TV control", IsLg ? $"LG on HDMI {LgHdmiPort}" : $"Android TV on HDMI {TvHdmiPort}"));
                // The address was typed on the TV step; here it is enough to know it is there.
                list.Add(("TV on the network", IsLg ? (LgPaired ? "Paired" : "Not paired yet") : TvAddress.Length == 0 ? "Address not set yet" : "Address set"));
            }
            else list.Add(("TV control", "Off: you switch the TV's input yourself"));
            list.Add(("Sound on the couch", AudioDevice.Length == 0 ? "Not switched" : SwitchPreview.DeviceName(SoundLabel(AudioDevice))));
            list.Add(("Controller", ControllerId.Length == 0 ? "Any controller" : "Only this " + ControllerName(ControllerId)));
            if (OffersStartWithWindows) list.Add((Couch.Core.Install.Autostart.Title, OnOff(StartWithWindows)));
            return list;
        }
    }

    /// <summary>The device a saved name part points at now, else the part itself.</summary>
    private string SoundLabel(string part) =>
        Devices.FirstOrDefault(d => d.Name.Contains(part, StringComparison.OrdinalIgnoreCase))?.Name ?? part;

    /// <summary>
    /// After Save: how to start couch mode the first time and how to come back, in order. What is
    /// said fits the choices: a TV Maru cannot switch is switched by hand first, the shortcut is
    /// only named when it is on, and a PC that does not start Maru with Windows is told so.
    /// </summary>
    public IReadOnlyList<string> FirstTimeSteps
    {
        get
        {
            var s = Result;
            string app = Couch.Core.Brand.AppName;
            var steps = new List<string>();
            if (!TvControl || Same(TvBrand, "none") || TvNotSetUp || MissingTools.Count > 0)
                steps.Add("Turn the TV on with its own remote and choose the HDMI input this PC is plugged into.");
            string wait = s.CouchIdleSeconds > 0 ? $"for {s.CouchIdleSeconds} seconds" : "until the PC is idle";
            steps.Add($"Leave the mouse and keyboard alone {wait}, then turn your controller on. {app} opens on the TV.");
            var go = Couch.Core.Input.PadCombo.ForCouch(s);
            if (go == Couch.Core.Input.GamepadButtons.Guide)
                steps.Add("In a hurry? With the controller on, press the Xbox button (PS on PlayStation, Home on Switch).");
            else if (go != Couch.Core.Input.GamepadButtons.None && go != Couch.Core.QuickMenu.QuickMenuChord.Buttons)
                steps.Add($"In a hurry? With the controller on, hold {new Couch.Core.Input.PadCombo(go).Words} for 2 seconds.");
            else if (go != Couch.Core.Input.GamepadButtons.None)
                steps.Add("In a hurry? With the controller on, hold View and Menu for 2 seconds (Create and Options on PlayStation, minus and plus on Switch).");
            var hotkey = Couch.Core.Input.Hotkey.Parse(s.Hotkey).Hotkey;
            bool keys = hotkey is not null;
            steps.Add((keys ? $"To start from the keyboard, press {hotkey}" : "To start with the mouse, right-click the icon by the clock and choose TV mode")
                + (keys ? ". The same keys bring you back." : ". Desk mode there brings you back."));
            steps.Add($"To leave the TV, press {Design.Controls.CouchButtonGlyph.WordFor(Design.Controls.HintButton.B, Design.Controls.CouchButtonGlyph.Family)} on Home and choose Exit to desktop. Your screens and sound return as they were.");
            if (OffersStartWithWindows && !StartWithWindows)
                steps.Add($"After a restart, open {app} from the Start menu first. {Couch.Core.Install.Autostart.Title} in Settings does that for you.");
            return steps;
        }
    }

    public IReadOnlyList<string> PairingPreview { get { var s = Result; return SwitchPreview.Pairing(s, TvAddress, _wakeCommand(s)); } }
    public IReadOnlyList<string> EnterPreview { get { var s = Result; return SwitchPreview.Enter(s, Facts(s)); } }
    public IReadOnlyList<string> LeavePreview { get { var s = Result; return SwitchPreview.Leave(s, Facts(s)); } }

    /// <summary>The TV is to be controlled but has no address yet (an LG: is not paired yet).</summary>
    public bool TvNotSetUp => TvControl && !Same(TvBrand, "none") && (IsLg ? !LgPaired : TvAddress.Length == 0);

    /// <summary>
    /// Saves settings.json, the TV address if it changed, and the setup-done mark (setup.json,
    /// through <paramref name="markDone"/>, which returns a line for the log). The only writes
    /// setup makes. Couch mode can start only once the mark is written (FirstRun).
    /// </summary>
    public string Save(ISettingsStore store, Func<string, string> saveTvAddress, Func<string>? markDone = null)
    {
        // settings.json read again first, as the settings screen does:
        // setup's choices go onto the file as it is now, and a file that cannot be opened just
        // now is not written over. Setup read it as it opened; read then while another program
        // held it, every other setting was a default, and this wrote those defaults over the
        // file.
        var fresh = store.Load();
        if (store.LoadUnreadable)
        {
            SaveMessage = "Not saved: settings.json could not be read just now. Try again in a moment.";
            return SaveMessage;
        }
        var result = store.Save(On(fresh));
        if (!result.Saved)
        {
            SaveMessage = "Not saved: " + result.Message;
            return SaveMessage;
        }
        try { MarkLine = markDone?.Invoke() ?? ""; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            SaveMessage = $"Settings saved, but {Couch.Core.Brand.AppName} could not note that setup is done: " + ex.Message;
            MarkLine = "setup: could not write setup.json: " + ex.Message;
            return SaveMessage;
        }
        string address = "";
        // An LG's address is saved by pairing (lg-tv.json); tv-address.txt is the Android TV's.
        if (!IsLg && TvAddress != _savedAndroidAddress)
        {
            try
            {
                address = saveTvAddress(TvAddress).Length > 0 ? " The TV's address is saved too." : " The TV's address is removed.";
                _savedAndroidAddress = TvAddress;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                SaveMessage = "Settings saved, but the TV address could not be saved: " + ex.Message;
                return SaveMessage;
            }
        }
        // Only a choice that differs from how it is: a PC already starting Maru is left as it is.
        if (_autostart is not null && StartWithWindows != _startsNow)
        {
            if (_autostart.Switch(StartWithWindows) is { } refused)
            {
                SaveMessage = $"Settings saved, but {Couch.Core.Install.Autostart.Title} could not be switched {(StartWithWindows ? "on" : "off")}. {refused}";
                return SaveMessage;
            }
            _startsNow = StartWithWindows;
        }
        Saved = true;
        SaveMessage = "Saved." + address;
        return SaveMessage;
    }

    private static string ScreenNote(DetectedScreen s) =>
        s.Main ? "Main display now" : s.InUse ? "In use now" : "Not in use now";

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

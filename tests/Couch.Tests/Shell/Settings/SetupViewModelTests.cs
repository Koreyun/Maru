using Couch.Core.Displays;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Shell.Pages.Settings;
using Couch.Shell.Pages.Setup;

namespace Couch.Tests.Shell.Settings;

/// <summary>A PC for setup to read. It has no way to change anything, as the real probe has none.</summary>
internal sealed class FakeProbe : ISetupProbe
{
    private const string Class = @"{4d36e96e-e325-11ce-bfc1-08002be10318}";
    public static MonitorEntry M(string id, bool active, bool primary, string output) =>
        new($@"MONITOR\{id}\{Class}\0001", active, primary, output, active ? 3 : 0);

    public DisplayReport Report { get; set; } = new(
    [
        M("GSM5CE9", true, true, @"\\.\DISPLAY1"),
        M("AOC2590", true, false, @"\\.\DISPLAY2"),
        M("HEC002F", false, false, @"\\.\DISPLAY3"),
    ], 2);
    public List<AudioDevice> Devices { get; } = [new("{spk}", "Speakers (Realtek)"), new("{hdmi}", "LG ULTRAGEAR (NVIDIA High Definition Audio)")];
    public string? Default { get; set; } = "{spk}";
    public int Mask { get; set; } = 1;
    public HashSet<string> Present { get; } = ["VID_045E&PID_0B13"];
    public string Address { get; set; } = "";
    public HashSet<string> Files { get; } = [];
    public int Reads { get; private set; }

    public DisplayReport ReadDisplays() { Reads++; return Report; }
    public IReadOnlyList<AudioDevice> PlaybackDevices() => Devices;
    public string? DefaultPlaybackId() => Default;
    public int ControllerMask() => Mask;
    public bool ControllerPresent(string hardwareIdPart) => Present.Contains(hardwareIdPart);
    public string TvAddress() => Address;
    public bool FileExists(string path) => Files.Contains(path);
}

public class SetupViewModelTests
{
    private readonly FakeProbe _probe = new();

    private SetupViewModel Vm(CouchSettings? s = null) => new(s ?? TestPc.Settings, _probe, _ => "input keyevent 224");

    [Fact]
    public void It_starts_from_what_windows_reports_and_the_current_settings()
    {
        var vm = Vm();
        Assert.Equal("HEC002F", vm.TvId);
        Assert.Equal(["GSM5CE9", "AOC2590"], vm.DeskIds);
        Assert.Equal("GSM5CE9", vm.MainDesk);
        Assert.Equal(SetupStep.Welcome, vm.Step);
    }

    [Fact]
    public void A_downloaded_adb_is_used_and_no_longer_missing()
    {
        var vm = Vm();
        Assert.Contains(vm.MissingTools, t => t.Tool == "adb");

        const string downloaded = @"%LOCALAPPDATA%\Maru\tools\platform-tools\adb.exe";
        _probe.Files.Add(downloaded);
        vm.UseDownloadedAdb(downloaded);

        Assert.Equal(downloaded, vm.Result.AdbPath);
        Assert.DoesNotContain(vm.MissingTools, t => t.Tool == "adb");
    }

    [Fact]
    public void Saving_unchanged_choices_changes_no_setting()
    {
        var vm = Vm();
        Assert.Empty(SettingsCatalog.Differences(TestPc.Settings, vm.Result));
        Assert.Empty(vm.Changes);
    }

    [Fact]
    public void The_steps_go_in_order_and_back()
    {
        var vm = Vm();
        var seen = new List<SetupStep> { vm.Step };
        while (vm.Next()) seen.Add(vm.Step);
        Assert.Equal(Enum.GetValues<SetupStep>(), seen);
        Assert.True(vm.IsLast);
        Assert.True(vm.Back());
        Assert.Equal(SetupStep.TestSwitch, vm.Step);
    }

    [Fact]
    public void Desk_screens_cannot_be_empty()
    {
        var vm = Vm();
        vm.GoTo(SetupStep.DeskScreens);
        vm.ToggleDesk("GSM5CE9");
        vm.ToggleDesk("AOC2590");
        Assert.NotNull(vm.Problem);
        Assert.False(vm.Next());
        vm.ToggleDesk("AOC2590");
        Assert.True(vm.Next());
        Assert.Equal("AOC2590", vm.MainDesk);
    }

    [Fact]
    public void Picking_a_desk_screen_as_the_tv_takes_it_off_the_desk()
    {
        var vm = Vm();
        vm.SetTv("AOC2590");
        Assert.Equal(["GSM5CE9"], vm.DeskIds);
        vm.ToggleDesk("AOC2590"); // the TV cannot also be a desk screen
        Assert.Equal(["GSM5CE9"], vm.DeskIds);
    }

    [Fact]
    public void The_main_desk_screen_is_saved_first()
    {
        var vm = Vm();
        vm.SetMainDesk("AOC2590");
        Assert.Equal(["AOC2590", "GSM5CE9"], vm.Result.DeskMonitorIds);
        Assert.Contains(vm.Changes, c => c.StartsWith("Desk screens:"));
    }

    [Fact]
    public void Tv_choices_reach_the_settings()
    {
        var vm = Vm();
        vm.SetHdmiPort(2);
        vm.SetTvBrand("none");
        var s = vm.Result;
        Assert.Equal(2, s.TvHdmiPort);
        Assert.Equal("none", s.TvBrand);
        Assert.False(s.TvControl);
        Assert.False(vm.TvNotSetUp);
    }

    [Fact]
    public void A_bad_address_is_refused_and_a_good_one_gets_the_port()
    {
        var vm = Vm();
        Assert.NotNull(vm.SetTvAddress("192.168.1"));
        Assert.Equal("", vm.TvAddress);
        Assert.True(vm.TvNotSetUp);
        Assert.Null(vm.SetTvAddress("192.168.1.50"));
        Assert.Equal("192.168.1.50:5555", vm.TvAddress);
        Assert.False(vm.TvNotSetUp);
        Assert.Contains(vm.PairingPreview, l => l.Contains("Allow USB debugging?"));
    }

    [Fact]
    public void Sound_options_are_the_devices_plus_none_and_a_missing_tv_device()
    {
        var vm = Vm(); // CouchAudioDevice = HISENSE, not connected at the desk
        var options = vm.SoundOptions;
        Assert.Equal("HISENSE", options[0].Value);
        Assert.Equal("Appears when the TV is on", options[0].Note); // short enough to sit beside the name
        Assert.Contains(options, o => o.Value == "Speakers (Realtek)" && o.Note == "In use now");
        Assert.Equal("", options[^1].Value);
        vm.SetAudioDevice("");
        Assert.Equal("", vm.Result.CouchAudioDevice);
    }

    [Fact]
    public void The_controller_step_reports_and_offers_any_controller()
    {
        var vm = Vm();
        Assert.Contains(vm.ControllerFacts, f => f == "One Xbox controller is connected now.");
        Assert.DoesNotContain(vm.ControllerFacts, f => f.Contains("slot"));
        Assert.Contains(vm.ControllerOptions, o => o.Note.Contains("connected now"));
        // Hardware ids stay in the settings; the screen says what the controller is.
        Assert.DoesNotContain(vm.ControllerOptions, o => o.Note.Contains("VID_"));
        Assert.DoesNotContain(vm.ControllerFacts, f => f.Contains("VID_"));
        vm.SetController("");
        Assert.Equal("", vm.Result.ControllerHardwareId);
        _probe.Mask = 0;
        vm.Refresh();
        Assert.Contains(vm.ControllerFacts, f => f.StartsWith("No Xbox controller"));
    }

    [Fact]
    public void Test_the_switch_is_a_preview_and_reads_nothing_new()
    {
        var vm = Vm();
        int reads = _probe.Reads;
        Assert.Contains(vm.EnterPreview, l => l.Contains("only on the TV (Hisense screen)"));
        Assert.Contains(vm.LeavePreview, l => l.Contains("arrangement back"));
        Assert.Equal(reads, _probe.Reads);
    }

    [Fact]
    public void Save_writes_settings_and_a_new_tv_address_only()
    {
        var store = new MemorySettingsStore();
        var vm = Vm();
        vm.SetHdmiPort(1);
        var saved = new List<string>();
        string message = vm.Save(store, a => { saved.Add(a); return a; });
        Assert.True(vm.Saved);
        Assert.Equal(1, store.Current.TvHdmiPort);
        Assert.Empty(saved); // no address typed: tv-address.txt untouched
        Assert.StartsWith("Saved.", message);

        var vm2 = Vm();
        vm2.SetTvAddress("10.0.0.9");
        vm2.Save(store, a => { saved.Add(a); return a; });
        Assert.Equal(["10.0.0.9:5555"], saved);
    }

    private sealed class HeldFileStore(CouchSettings onDisk) : ISettingsStore
    {
        public bool Held { get; set; }
        public CouchSettings OnDisk { get; private set; } = onDisk;
        public int Saves { get; private set; }
        public bool LoadUnreadable => Held;
        public CouchSettings Load() => Held ? TestPc.Settings : SettingsCatalog.Clone(OnDisk);
        public SettingsWriteResult Save(CouchSettings settings)
        {
            OnDisk = SettingsCatalog.Clone(settings);
            Saves++;
            return new SettingsWriteResult(true, true, 0, null, "saved");
        }
    }

    // Whole-night review, 2026-12-09: setup read settings.json once, as it opened. Read while
    // another program held the file, every other setting was a default, and Save wrote them all.
    [Fact]
    public void Save_keeps_the_other_settings_in_the_file_when_setup_opened_on_a_held_file()
    {
        var store = new HeldFileStore(SettingsCatalog.With(TestPc.Settings, nameof(CouchSettings.ShowSplash), false)) { Held = true };
        var vm = Vm(store.Load());
        vm.SetHdmiPort(1);
        store.Held = false;
        vm.Save(store, a => a);
        Assert.True(vm.Saved);
        Assert.Equal(1, store.OnDisk.TvHdmiPort);
        Assert.False(store.OnDisk.ShowSplash);
    }

    [Fact]
    public void Save_over_a_file_held_just_now_writes_nothing_and_says_so()
    {
        var store = new HeldFileStore(SettingsCatalog.With(TestPc.Settings, nameof(CouchSettings.ShowSplash), false));
        var vm = Vm(store.Load());
        vm.SetHdmiPort(1);
        store.Held = true;
        bool addressSaved = false;
        string message = vm.Save(store, a => { addressSaved = true; return a; });
        Assert.False(vm.Saved);
        Assert.False(addressSaved);
        Assert.Equal(0, store.Saves);
        Assert.StartsWith("Not saved", message);
    }

    [Fact]
    public void A_failed_save_says_so_and_does_not_save_the_address()
    {
        var store = new MemorySettingsStore { Fail = true };
        var vm = Vm();
        vm.SetTvAddress("10.0.0.9");
        bool addressSaved = false;
        string message = vm.Save(store, a => { addressSaved = true; return a; });
        Assert.False(vm.Saved);
        Assert.False(addressSaved);
        Assert.StartsWith("Not saved", message);
    }

    [Fact]
    public void An_existing_address_is_kept_and_not_written_again()
    {
        _probe.Address = "192.168.1.50:5555";
        var vm = Vm();
        Assert.Equal("192.168.1.50:5555", vm.TvAddress);
        bool written = false;
        vm.Save(new MemorySettingsStore(), a => { written = true; return a; });
        Assert.False(written);
    }

    // ---- the whole wizard, headless (A-12): a new PC from Welcome to Save ----

    [Fact]
    public void A_new_pc_walks_every_step_it_has_to_answer_and_ends_set_up()
    {
        var files = new Couch.Tests.Fakes.FakeFileSystem();
        var paths = new Couch.Core.IO.AppPaths(@"C:\Users\test\AppData\Local"); // never the real data folder
        var store = new FileSettingsStore(files, paths);
        var probe = new SimulatedSetupProbe(newPc: true);
        var firstRun = SettingsRoutes.FirstRunFor(files, paths, probe);
        Assert.True(firstRun.IsNeeded());

        var vm = new SetupViewModel(store.Load(), probe, _ => "input keyevent 224");
        var seen = new List<SetupStep>();
        do
        {
            seen.Add(vm.Step);
            switch (vm.Step)
            {
                case SetupStep.TvScreen:
                    // The owner's TV is not on this PC: the TV Windows has seen but is not using is suggested.
                    Assert.Equal("SAM7066", vm.TvId);
                    break;
                case SetupStep.Tv:
                    // A Samsung cannot be controlled, so that is what is ticked; here the person says otherwise.
                    Assert.Equal("none", vm.TvBrand);
                    vm.SetTvBrand("androidtv");
                    Assert.Null(vm.SetTvAddress("192.168.1.80"));
                    vm.SetHdmiPort(2);
                    break;
                case SetupStep.Sound:
                    Assert.Equal("SAMSUNG", vm.AudioDevice); // the TV's own sound, already chosen
                    break;
                case SetupStep.Controller:
                    vm.SetController("");
                    break;
                case SetupStep.TestSwitch:
                    // No adb.exe on this PC: named, with what to do. Screens need no tool.
                    Assert.Equal(["adb"], vm.MissingTools.Select(m => m.Tool));
                    var r = vm.Rehearse();
                    Assert.True(r.Passed, string.Join("\n", r.Problems.Concat(r.Log)));
                    Assert.Contains(vm.RehearsalSteps, l => l.StartsWith("Change the screens: /disable DEL41A9", StringComparison.Ordinal));
                    break;
            }
        }
        while (vm.Next());
        // One screen besides the TV: it is the desk, and the main one, without asking.
        Assert.Equal(Enum.GetValues<SetupStep>().Except([SetupStep.DeskScreens, SetupStep.MainDesk]), seen);
        Assert.Equal(["DEL41A9"], vm.DeskIds);
        Assert.Null(vm.Rehearsal); // moving on clears it

        string addressSaved = "";
        string message = vm.Save(store, a => addressSaved = a, () => { firstRun.MarkDone("1.0.0", DateTime.UtcNow); return "marked"; });
        Assert.True(vm.Saved, message);
        Assert.Equal("marked", vm.MarkLine);
        Assert.Equal("192.168.1.80:5555", addressSaved);
        var saved = new Couch.Core.Settings.SettingsLoader(files, paths).Load().Settings;
        Assert.Equal("SAM7066", saved.TvMonitorId);
        Assert.Equal(["DEL41A9"], saved.DeskMonitorIds);
        Assert.Equal(2, saved.TvHdmiPort);
        Assert.Equal("SAMSUNG", saved.CouchAudioDevice);
        Assert.False(firstRun.IsNeeded()); // a second start opens Home, and couch mode may start
    }

    [Fact]
    public void Setup_is_not_marked_done_when_the_settings_cannot_be_saved()
    {
        var vm = Vm();
        bool marked = false;
        vm.Save(new MemorySettingsStore { Fail = true }, a => a, () => { marked = true; return ""; });
        Assert.False(marked);
        Assert.False(vm.Saved);
    }

    [Fact]
    public void A_mark_that_cannot_be_written_is_said_plainly()
    {
        var vm = Vm();
        string message = vm.Save(new MemorySettingsStore(), a => a, () => throw new IOException("disk is read only"));
        Assert.False(vm.Saved);
        Assert.Contains("could not note that setup is done", message);
    }

    [Fact]
    public void The_owners_pc_rehearses_with_the_tools_in_place()
    {
        var vm = new SetupViewModel(TestPc.Settings, new SimulatedSetupProbe(), _ => "");
        vm.GoTo(SetupStep.TestSwitch);
        Assert.Empty(vm.MissingTools);
        Assert.True(vm.Rehearse().Passed);
    }
}

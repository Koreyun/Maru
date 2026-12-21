using Couch.Core.Displays;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Core.Setup;

namespace Couch.Tests.Setup;

public class SetupRulesTests
{
    private const string Class = @"{4d36e96e-e325-11ce-bfc1-08002be10318}";

    private static MonitorEntry M(string id, string instance, bool active, bool primary, string output) =>
        new($@"MONITOR\{id}\{Class}\{instance}", active, primary, output, active ? 3 : 0);

    /// <summary>The owner's desk: LG main, AOC beside it, the TV only as ghost entries.</summary>
    internal static DisplayReport Desk() => new(
    [
        M("HEC002F", "0000", false, false, @"\\.\DISPLAY1"),
        M("GSM5CE9", "0006", true, true, @"\\.\DISPLAY1"),
        M("AOC2590", "0001", true, false, @"\\.\DISPLAY2"),
        M("HEC002F", "0000", false, false, @"\\.\DISPLAY3"),
    ], 2);

    [Fact]
    public void Screens_are_listed_once_each_in_use_first_and_ghosts_are_not_in_use()
    {
        var screens = SetupRules.Screens(Desk());
        Assert.Equal(["GSM5CE9", "AOC2590", "HEC002F"], screens.Select(s => s.ShortId));
        Assert.True(screens[0].Main);
        Assert.Equal(@"\\.\DISPLAY2", screens[1].Output);
        Assert.False(screens[2].InUse);
        Assert.Equal("", screens[2].Output);
    }

    [Fact]
    public void The_tv_in_the_settings_is_suggested_when_windows_knows_it()
    {
        var screens = SetupRules.Screens(Desk());
        Assert.Equal("HEC002F", SetupRules.SuggestTv(screens, "HEC002F", ["GSM5CE9"]));
    }

    [Fact]
    public void On_a_new_pc_a_known_screen_that_is_not_in_use_is_suggested_as_the_tv()
    {
        var screens = SetupRules.Screens(Desk());
        Assert.Equal("HEC002F", SetupRules.SuggestTv(screens, "XYZ0001", []));
    }

    [Fact]
    public void With_every_screen_in_use_the_tv_is_not_the_main_one()
    {
        var report = new DisplayReport([M("GSM5CE9", "1", true, true, @"\\.\DISPLAY1"), M("SAM0101", "2", true, false, @"\\.\DISPLAY2")], 2);
        Assert.Equal("SAM0101", SetupRules.SuggestTv(SetupRules.Screens(report), "", []));
    }

    [Fact]
    public void Desk_screens_suggested_are_the_known_ones_or_every_other_screen_in_use()
    {
        var screens = SetupRules.Screens(Desk());
        Assert.Equal(["GSM5CE9", "AOC2590"], SetupRules.SuggestDesk(screens, "HEC002F", ["GSM5CE9", "AOC2590"]));
        Assert.Equal(["GSM5CE9", "AOC2590"], SetupRules.SuggestDesk(screens, "HEC002F", ["NOPE123"]));
        Assert.Equal(["AOC2590"], SetupRules.SuggestDesk(screens, "GSM5CE9", ["GSM5CE9", "AOC2590"]));
    }

    [Fact]
    public void The_main_desk_screen_is_windows_main_display()
    {
        var screens = SetupRules.Screens(Desk());
        Assert.Equal("GSM5CE9", SetupRules.DetectMainDesk(screens, ["AOC2590", "GSM5CE9"]));
        Assert.Equal("AOC2590", SetupRules.DetectMainDesk(screens, ["AOC2590"]));
        Assert.Equal("", SetupRules.DetectMainDesk(screens, []));
    }

    [Fact]
    public void The_main_desk_screen_goes_first()
    {
        Assert.Equal(["GSM5CE9", "AOC2590"], SetupRules.MainFirst(["AOC2590", "GSM5CE9"], "GSM5CE9"));
        Assert.Equal(["AOC2590"], SetupRules.MainFirst(["AOC2590", "aoc2590"], "AOC2590"));
    }

    [Theory]
    [InlineData("192.168.1.50", "192.168.1.50:5555")]
    [InlineData(" 192.168.1.50:5556 ", "192.168.1.50:5556")]
    [InlineData("living-room-tv", "living-room-tv:5555")]
    [InlineData("tv.local:5555", "tv.local:5555")]
    public void Good_tv_addresses_are_accepted_with_the_adb_port(string typed, string saved)
    {
        var (ok, address, problem) = SetupRules.ParseTvAddress(typed);
        Assert.True(ok, problem);
        Assert.Equal(saved, address);
    }

    [Theory]
    [InlineData("")]
    [InlineData("192.168.1")]
    [InlineData("192.168.1.300")]
    [InlineData("192.168.1.5:abc")]
    [InlineData("192.168.1.5:70000")]
    [InlineData("my tv")]
    [InlineData("http://tv")]
    public void Bad_tv_addresses_are_explained(string typed)
    {
        var (ok, _, problem) = SetupRules.ParseTvAddress(typed);
        Assert.False(ok);
        Assert.EndsWith(".", problem);
    }
}

public class SwitchPreviewTests
{
    private static readonly AudioDevice Speakers = new("{speakers}", "Speakers (Realtek)");
    private static readonly AudioDevice Tv = new("{tv}", "HISENSE (NVIDIA High Definition Audio)");

    private static PreviewFacts Facts(string address = "192.168.1.50:5555", params AudioDevice[] devices) => new(
        SetupRules.Screens(SetupRulesTests.Desk()),
        devices.Length == 0 ? [Speakers] : devices,
        "{speakers}",
        address,
        "input keyevent 224 && am start ...");

    [Fact]
    public void Entering_follows_the_session_order()
    {
        var steps = SwitchPreview.Enter(TestPc.Settings, Facts());
        int I(string part) => steps.ToList().FindIndex(s => s.Contains(part));

        Assert.True(I("Wake the screens") < I("Wake the TV"));
        Assert.True(I("Wake the TV") < I("loading screen"));
        Assert.True(I("Remember the desk's sound") < I("Remember where every desk window"));
        Assert.True(I("Remember where every desk window") < I("only on the TV"));
        Assert.True(I("only on the TV") < I("Open Maru"));
        Assert.True(I("Open Maru") < I("Send the sound"));
        Assert.Contains(steps, s => s.Contains("HDMI 3") && s.Contains("192.168.1.50") && !s.Contains(":5555"));
        Assert.Contains(steps, s => s.Contains("second time"));
        Assert.Contains(steps, s => s.Contains("(Speakers)")); // the device as people call it
    }

    [Fact]
    public void An_unpaired_tv_is_said_plainly()
    {
        var steps = SwitchPreview.Enter(TestPc.Settings, Facts(address: ""));
        Assert.Contains(steps, s => s.Contains("not paired"));
        Assert.DoesNotContain(steps, s => s.Contains("second time"));
    }

    [Fact]
    public void Tv_control_off_leaves_the_tv_alone()
    {
        var s = SettingsCatalog.With(TestPc.Settings, "TvControl", false);
        Assert.Contains(SwitchPreview.Enter(s, Facts()), x => x.StartsWith("Leave the TV alone"));
        Assert.DoesNotContain(SwitchPreview.Leave(s, Facts()), x => x.Contains("TV to"));
    }

    [Fact]
    public void The_tv_sound_found_now_is_named_otherwise_the_wait_is_explained()
    {
        Assert.Contains(SwitchPreview.Enter(TestPc.Settings, Facts("a:1", Speakers, Tv)), s => s == "Send the sound to Hisense.");
        Assert.Contains(SwitchPreview.Enter(TestPc.Settings, Facts("a:1", Speakers)), s => s.Contains("once Windows lists it"));
    }

    [Fact]
    public void A_tv_windows_does_not_know_is_explained()
    {
        var s = SettingsCatalog.With(TestPc.Settings, "TvMonitorId", "SAM0101");
        Assert.Contains(SwitchPreview.Enter(s, Facts()), x => x.Contains("does not list it"));
    }

    [Theory]
    [InlineData("none", "Leave the screens as they are.")]
    [InlineData("extend", "Win+P mode \"extend\"")]
    [InlineData("layout", "couch layout")]
    public void Every_display_mode_is_described(string mode, string expected)
    {
        var s = SettingsCatalog.With(TestPc.Settings, "CouchDisplay", mode);
        Assert.Contains(SwitchPreview.Enter(s, Facts()), x => x.Contains(expected));
    }

    [Fact]
    public void Leaving_puts_everything_back_including_the_workaround()
    {
        var steps = SwitchPreview.Leave(TestPc.Settings, Facts());
        Assert.Equal("Send the TV to its home screen.", steps[0]);
        Assert.Contains(steps, s => s.Contains("arrangement back exactly"));
        Assert.Contains(steps, s => s.Contains("HDR off and on"));
        Assert.Contains(steps, s => s.Contains("Give the sound back to Speakers."));
        Assert.Contains(steps, s => s.Contains("animations back"));
    }

    [Fact]
    public void Pairing_explains_the_allow_prompt_and_never_claims_to_contact_the_tv()
    {
        var lines = SwitchPreview.Pairing(TestPc.Settings, "192.168.1.50:5555", "input keyevent 224");
        Assert.Contains(lines, l => l.Contains("Allow USB debugging?") && l.Contains("Always allow"));
        Assert.Contains(lines, l => l.Contains("HDMI 3") && l.Contains("input keyevent 224"));
        Assert.Contains(lines, l => l.StartsWith("Setup does not contact the TV") && l.Contains("--address 192.168.1.50:5555 --live"));
        Assert.Contains(lines, l => l.Contains("adb.exe"));
    }

    [Fact]
    public void Pairing_an_lg_explains_its_accept_prompt_and_uses_its_own_input()
    {
        var lg = TestPc.After(new CouchSettings { TvBrand = "lg", TvWebOsInputId = "HDMI_2" });
        var lines = SwitchPreview.Pairing(lg, "192.168.1.50:5555", "x");
        Assert.Contains(lines, l => l.Contains("Choose Accept"));
        Assert.Contains(lines, l => l.Contains("lg-tv.json"));
        Assert.Contains(lines, l => l.Contains("HDMI 2"));
        Assert.DoesNotContain(lines, l => l.Contains("adb") || l.Contains("USB debugging"));
        Assert.Equal(2, SetupRules.TvHdmi(lg));
        Assert.Equal(3, SetupRules.TvHdmi(TestPc.After(new CouchSettings { TvHdmiPort = 3 })));
    }

    [Theory]
    [InlineData("HDMI_1", 1)]
    [InlineData("HDMI_4", 4)]
    [InlineData("hdmi_3", 3)]
    [InlineData("HDMI_9", 1)]
    [InlineData("AV_1", 1)]
    [InlineData("", 1)]
    public void An_lg_input_id_gives_its_hdmi_number(string id, int hdmi)
    {
        Assert.Equal(hdmi, SetupRules.LgHdmi(id));
        Assert.Equal("HDMI_" + hdmi, SetupRules.LgInputId(hdmi));
    }

    [Fact]
    public void Pairing_needs_an_address_and_tv_control()
    {
        Assert.Single(SwitchPreview.Pairing(TestPc.Settings, "", "x"), l => l.Contains("address first"));
        var off = SettingsCatalog.With(TestPc.Settings, "TvBrand", "none");
        Assert.Single(SwitchPreview.Pairing(off, "1.2.3.4:5555", "x"), l => l.Contains("nothing to pair"));
        var builtin = SettingsCatalog.With(TestPc.Settings, "TvAdbClient", "builtin");
        Assert.Contains(SwitchPreview.Pairing(builtin, "1.2.3.4:5555", "x"), l => l.Contains("built-in"));
    }

    [Fact]
    public void Switching_the_workaround_off_takes_it_out_of_the_plan()
    {
        var s = SettingsCatalog.With(TestPc.Settings, "RefreshHdrOnReturn", false);
        Assert.DoesNotContain(SwitchPreview.Leave(s, Facts()), x => x.Contains("HDR"));
    }

    [Fact]
    public void The_checklist_is_a_few_plain_lines()
    {
        var names = new Dictionary<string, string> { ["GSM5CE9"] = "LG Ultragear", ["AOC2590"] = "AOC screen", ["HEC002F"] = "Hisense" };
        var f = Facts(devices: [Speakers, Tv]) with { ScreenNames = names };
        var lines = SwitchPreview.Checklist(TestPc.Settings, f);
        Assert.Equal(
        [
            "The TV wakes and switches to HDMI 3",
            "The picture moves to the TV, and LG Ultragear and AOC screen turn off",
            "The sound goes to Hisense",
            "Maru opens on the TV",
            "Leaving the TV puts the desk back exactly as it was",
        ], lines);
        Assert.DoesNotContain(lines, l => l.Contains(':') && l.Contains("5555"));
    }

    [Fact]
    public void The_checklist_says_plainly_what_is_left_to_the_person()
    {
        var unpaired = SwitchPreview.Checklist(TestPc.Settings, Facts(address: ""));
        Assert.Contains("The TV is not paired yet: switch it to this PC yourself", unpaired);
        var quiet = SettingsCatalog.With(SettingsCatalog.With(TestPc.Settings, "CouchAudioDevice", ""), "TvControl", false);
        var lines = SwitchPreview.Checklist(quiet, Facts());
        Assert.Contains("The sound stays where it is", lines);
        Assert.Contains("The TV is left alone: switch it to this PC yourself", lines);
    }

    [Fact]
    public void The_details_name_screens_and_hide_the_usual_port()
    {
        var names = new Dictionary<string, string> { ["HEC002F"] = "Hisense" };
        var steps = SwitchPreview.Enter(TestPc.Settings, Facts() with { ScreenNames = names });
        Assert.Contains(steps, s => s.Contains("(Hisense)"));
        Assert.DoesNotContain(steps, s => s.Contains("HEC002F") || s.Contains(":5555"));
    }

    [Theory]
    [InlineData("192.168.1.50:5555", "192.168.1.50")]
    [InlineData("192.168.1.50:5556", "192.168.1.50:5556")]
    [InlineData("tv.local", "tv.local")]
    [InlineData("", "")]
    public void Addresses_show_the_port_only_when_it_is_not_the_usual_one(string address, string shown)
    {
        Assert.Equal(shown, SetupRules.ShowAddress(address));
    }

    [Theory]
    [InlineData("Speakers (Realtek(R) Audio)", "Speakers")]
    [InlineData("HISENSE", "Hisense")]
    [InlineData("LG ULTRAGEAR (NVIDIA High Definition Audio)", "LG UltraGear")]
    [InlineData("LG ULTRAGEAR+ (NVIDIA High Definition Audio)", "LG UltraGear+")]
    public void Sound_devices_lose_their_driver_part(string name, string shown)
    {
        Assert.Equal(shown, SwitchPreview.DeviceName(name));
    }
}

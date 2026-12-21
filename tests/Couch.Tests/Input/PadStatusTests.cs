using Couch.Core.Input;

namespace Couch.Tests.Input;

/// <summary>Families by vendor ID, battery steps and words, player numbers, the low-battery toast's once-per-session rule and the glyphs following the pad in use.</summary>
public class PadStatusTests
{
    private static PadInfo XInput(int slot, PadLink link = PadLink.Wireless, PadBattery? battery = null) =>
        new(XInputId(slot), PadSource.XInput, PadFamily.Xbox, "Xbox controller", link, battery ?? new PadBattery(BatteryLevel.Full), XInputSlot: slot);

    private static string XInputId(int slot) => "xinput:" + slot;

    private static PadInfo Wgi(string id, ushort vendor, ushort product = 0, PadLink link = PadLink.Wireless, PadBattery? battery = null)
    {
        var family = PadFamilies.FromVendor(vendor) ?? PadFamily.Xbox;
        return new(id, PadSource.GamingInput, family, PadFamilies.NameOf(family, product), link, battery ?? PadBattery.Unknown, VendorId: vendor, ProductId: product);
    }

    private sealed class FakeSource(params PadInfo[] pads) : IPadSource
    {
        public PadInfo[] Pads { get; set; } = pads;
        public bool Throw { get; set; }

        public IReadOnlyList<PadInfo> ReadPads() => Throw ? throw new InvalidOperationException("gone") : Pads;
    }

    private sealed class FakeActivity : IPadActivity
    {
        public string? LastUsedPad { get; set; }
        public long LastUsedAt { get; set; }
    }

    // ---- family by vendor and product ID ----

    [Theory]
    [InlineData(0x045E, PadFamily.Xbox)]
    [InlineData(0x054C, PadFamily.PlayStation)]
    [InlineData(0x057E, PadFamily.Switch)]
    public void The_vendor_id_names_the_family(int vendor, PadFamily family) =>
        Assert.Equal(family, PadFamilies.FromVendor((ushort)vendor));

    [Fact]
    public void Another_maker_is_no_family_of_its_own() => Assert.Null(PadFamilies.FromVendor(0x2DC8));

    [Theory]
    [InlineData(@"HID\VID_054C&PID_0CE6&MI_03\7&1&0&0000", 0x054C, 0x0CE6, PadFamily.PlayStation)]
    [InlineData(@"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&09CC\8&2&0&0000", 0x054C, 0x09CC, PadFamily.PlayStation)]
    [InlineData(@"HID\{00001124-0000-1000-8000-00805f9b34fb}_VID&0002057e_PID&2009\9&3&0&0000", 0x057E, 0x2009, PadFamily.Switch)]
    [InlineData(@"HID\VID_045E&PID_0B13&IG_00\8&1&0&0000", 0x045E, 0x0B13, PadFamily.Xbox)]
    public void The_ids_are_read_from_usb_and_bluetooth_instance_ids(string instance, int vendor, int product, PadFamily family)
    {
        Assert.Equal(((ushort)vendor, (ushort)product), PadFamilies.IdsOf(instance));
        Assert.Equal(family, PadFamilies.FromInstanceId(instance));
    }

    [Fact]
    public void An_instance_id_without_ids_has_no_family()
    {
        Assert.Null(PadFamilies.IdsOf(@"ROOT\HIDCLASS\0000"));
        Assert.Null(PadFamilies.FromInstanceId("VID_ZZZZ&PID_0001"));
    }

    [Theory]
    [InlineData(PadFamily.PlayStation, 0x0CE6, "DualSense")]
    [InlineData(PadFamily.PlayStation, 0x09CC, "DualShock 4")]
    [InlineData(PadFamily.PlayStation, 0x1234, "PlayStation controller")]
    [InlineData(PadFamily.Switch, 0x2009, "Switch Pro Controller")]
    [InlineData(PadFamily.Switch, 0x1234, "Switch controller")]
    [InlineData(PadFamily.Xbox, 0x0B13, "Xbox controller")]
    public void Pads_have_plain_names(PadFamily family, int product, string name) =>
        Assert.Equal(name, PadFamilies.NameOf(family, (ushort)product));

    // ---- battery ----

    [Theory]
    [InlineData(0, BatteryLevel.Empty)]
    [InlineData(5, BatteryLevel.Empty)]
    [InlineData(6, BatteryLevel.Low)]
    [InlineData(20, BatteryLevel.Low)]
    [InlineData(21, BatteryLevel.Medium)]
    [InlineData(70, BatteryLevel.Medium)]
    [InlineData(71, BatteryLevel.Full)]
    [InlineData(100, BatteryLevel.Full)]
    public void A_percent_falls_into_xinputs_steps(int percent, BatteryLevel level) => Assert.Equal(level, PadBatteryRules.LevelOf(percent));

    [Theory]
    [InlineData(PadBatteryRules.XInputTypeWired, 3, PadLink.Wired, BatteryLevel.Unknown)]
    [InlineData(PadBatteryRules.XInputTypeAlkaline, 0, PadLink.Wireless, BatteryLevel.Empty)]
    [InlineData(PadBatteryRules.XInputTypeNimh, 1, PadLink.Wireless, BatteryLevel.Low)]
    [InlineData(PadBatteryRules.XInputTypeAlkaline, 2, PadLink.Wireless, BatteryLevel.Medium)]
    [InlineData(PadBatteryRules.XInputTypeNimh, 3, PadLink.Wireless, BatteryLevel.Full)]
    [InlineData(PadBatteryRules.XInputTypeUnknown, 3, PadLink.Unknown, BatteryLevel.Unknown)]
    [InlineData(PadBatteryRules.XInputTypeDisconnected, 0, PadLink.Unknown, BatteryLevel.Unknown)]
    public void Xinputs_battery_reading_becomes_a_link_and_a_level(byte type, byte level, PadLink link, BatteryLevel expected)
    {
        var (l, b) = PadBatteryRules.FromXInput(type, level);
        Assert.Equal(link, l);
        Assert.Equal(expected, b.Level);
    }

    [Fact]
    public void A_battery_report_becomes_a_percent_and_a_level()
    {
        var b = PadBatteryRules.FromReport(300, 2000, PadBatteryRules.StatusDischarging);
        Assert.Equal(15, b.Percent);
        Assert.Equal(BatteryLevel.Low, b.Level);
        Assert.True(b.IsLow);
    }

    [Fact]
    public void A_pad_on_the_charger_is_never_low()
    {
        var b = PadBatteryRules.FromReport(100, 2000, PadBatteryRules.StatusCharging);
        Assert.Equal(BatteryLevel.Empty, b.Level);
        Assert.True(b.Charging);
        Assert.False(b.IsLow);
    }

    [Theory]
    [InlineData(null, 2000, PadBatteryRules.StatusDischarging)]
    [InlineData(500, null, PadBatteryRules.StatusDischarging)]
    [InlineData(500, 0, PadBatteryRules.StatusDischarging)]
    [InlineData(500, 2000, PadBatteryRules.StatusNotPresent)]
    public void A_report_without_numbers_is_unknown(int? remaining, int? full, int status) =>
        Assert.Equal(PadBattery.Unknown, PadBatteryRules.FromReport(remaining, full, status));

    [Fact]
    public void The_battery_shows_only_on_a_battery_with_a_known_level()
    {
        Assert.True(XInput(0).ShowsBattery);
        Assert.False(XInput(0, PadLink.Wired).ShowsBattery);
        Assert.False(XInput(0, battery: PadBattery.Unknown).ShowsBattery);
    }

    [Theory]
    [InlineData(PadLink.Wired, BatteryLevel.Unknown, null, false, "Wired")]
    [InlineData(PadLink.Wireless, BatteryLevel.Unknown, null, false, "Battery unknown")]
    [InlineData(PadLink.Wireless, BatteryLevel.Full, null, false, "Full")]
    [InlineData(PadLink.Wireless, BatteryLevel.Medium, null, false, "Half full")]
    [InlineData(PadLink.Wireless, BatteryLevel.Low, null, false, "Low")]
    [InlineData(PadLink.Wireless, BatteryLevel.Low, 15, false, "15%, low")]
    [InlineData(PadLink.Wireless, BatteryLevel.Full, 80, true, "80%, charging")]
    public void The_battery_is_said_in_plain_words(PadLink link, BatteryLevel level, int? percent, bool charging, string words) =>
        Assert.Equal(words, PadBatteryRules.Words(XInput(0, link, new PadBattery(level, percent, charging))));

    // ---- player numbers ----

    [Fact]
    public void Xinput_pads_are_players_by_slot_then_the_others_in_the_order_they_came()
    {
        var roster = new PadRoster();
        roster.Merge([XInput(1)], [Wgi("ds", PadFamilies.Sony)]);
        var pads = roster.Merge([XInput(2), XInput(1)], [Wgi("pro", PadFamilies.Nintendo), Wgi("ds", PadFamilies.Sony)]);
        Assert.Equal(["xinput:1", "xinput:2", "ds", "pro"], pads.Select(p => p.Id));
        Assert.Equal([1, 2, 3, 4], pads.Select(p => p.Player));
    }

    [Fact]
    public void Xbox_pads_seen_by_both_sources_are_listed_once()
    {
        var pads = new PadRoster().Merge([XInput(0), XInput(1)], [Wgi("a", PadFamilies.Microsoft), Wgi("b", PadFamilies.Microsoft), Wgi("c", 0x2DC8)]);
        Assert.Equal(["xinput:0", "xinput:1"], pads.Select(p => p.Id));
    }

    [Fact]
    public void One_xbox_pad_without_an_xinput_battery_takes_windows_gaming_inputs()
    {
        var report = new PadBattery(BatteryLevel.Medium, 55);
        var pads = new PadRoster().Merge([XInput(0, PadLink.Unknown, PadBattery.Unknown)], [Wgi("a", PadFamilies.Microsoft, 0x0B13, PadLink.Wireless, report)]);
        var pad = Assert.Single(pads);
        Assert.Equal(report, pad.Battery);
        Assert.Equal(PadLink.Wireless, pad.Link);
        Assert.Equal("xinput:0", pad.Id);
    }

    [Fact]
    public void Two_xbox_pads_are_not_guessed_at()
    {
        var pads = new PadRoster().Merge([XInput(0, battery: PadBattery.Unknown), XInput(1, battery: PadBattery.Unknown)],
            [Wgi("a", PadFamilies.Microsoft, battery: new PadBattery(BatteryLevel.Low, 10)), Wgi("b", PadFamilies.Microsoft, battery: new PadBattery(BatteryLevel.Full, 90))]);
        Assert.All(pads, p => Assert.Equal(PadBattery.Unknown, p.Battery));
    }

    [Fact]
    public void Players_show_only_with_more_than_one_pad()
    {
        Assert.False(new PadSnapshot([XInput(0) with { Player = 1 }], PadFamily.Xbox).ShowPlayers);
        Assert.True(new PadSnapshot([XInput(0) with { Player = 1 }, XInput(1) with { Player = 2 }], PadFamily.Xbox).ShowPlayers);
    }

    // ---- the low-battery toast ----

    [Fact]
    public void A_low_pad_is_warned_about_once_per_session()
    {
        var warner = new LowBatteryWarner();
        var low = XInput(0, battery: new PadBattery(BatteryLevel.Low));
        Assert.Single(warner.Due([low]));
        Assert.Empty(warner.Due([low]));
        // It recovers (charged) and drops again: still the same session, still no second toast.
        Assert.Empty(warner.Due([XInput(0)]));
        Assert.Empty(warner.Due([low with { Battery = new PadBattery(BatteryLevel.Empty) }]));
        warner.Reset();
        Assert.Single(warner.Due([low]));
    }

    [Fact]
    public void Each_pad_is_warned_about_on_its_own()
    {
        var warner = new LowBatteryWarner();
        var lowBattery = new PadBattery(BatteryLevel.Low);
        Assert.Single(warner.Due([XInput(0, battery: lowBattery), XInput(1)]));
        Assert.Equal("xinput:1", Assert.Single(warner.Due([XInput(0, battery: lowBattery), XInput(1, battery: lowBattery)])).Id);
    }

    [Fact]
    public void Wired_charging_and_unknown_pads_are_never_warned_about()
    {
        var warner = new LowBatteryWarner();
        Assert.Empty(warner.Due([
            XInput(0, PadLink.Wired, new PadBattery(BatteryLevel.Low)),
            XInput(1, battery: new PadBattery(BatteryLevel.Low, 10, Charging: true)),
            XInput(2, battery: PadBattery.Unknown),
            XInput(3, battery: new PadBattery(BatteryLevel.Medium)),
        ]));
    }

    [Fact]
    public void The_monitor_raises_the_warning_once_and_logs_it()
    {
        var xinput = new FakeSource(XInput(0, battery: new PadBattery(BatteryLevel.Medium)));
        var monitor = new PadMonitor(xinput, null, null, Serilog.Core.Logger.None);
        var warned = new List<PadInfo>();
        monitor.LowBattery += warned.Add;
        monitor.Refresh();
        Assert.Empty(warned);
        xinput.Pads = [XInput(0, battery: new PadBattery(BatteryLevel.Low))];
        monitor.Refresh();
        monitor.Refresh();
        Assert.Single(warned);
        Assert.Equal("Controller battery is low", LowBatteryWarner.Message);
    }

    [Fact]
    public void With_no_pad_at_all_the_first_read_still_says_so()
    {
        // TV checks 2026-11-19: a shell started with no controller never heard "none", so its hints stayed on.
        var monitor = new PadMonitor(new FakeSource(), null, null, Serilog.Core.Logger.None);
        var seen = new List<PadSnapshot>();
        monitor.Changed += seen.Add;
        monitor.Refresh();
        Assert.Single(seen);
        Assert.Empty(seen[0].Pads);
        monitor.Refresh();
        Assert.Single(seen); // nothing new afterwards
    }

    [Fact]
    public void A_source_that_fails_leaves_the_other_working()
    {
        var gaming = new FakeSource(Wgi("ds", PadFamilies.Sony)) { Throw = true };
        var monitor = new PadMonitor(new FakeSource(XInput(0)), gaming, null, Serilog.Core.Logger.None);
        monitor.Refresh();
        Assert.Equal(["xinput:0"], monitor.Current.Pads.Select(p => p.Id));
        gaming.Throw = false;
        monitor.Refresh();
        Assert.Equal(2, monitor.Current.Pads.Count);
    }

    // ---- glyphs follow the pad in use ----

    [Fact]
    public void The_glyphs_follow_the_pad_pressed_last()
    {
        var activity = new FakeActivity();
        var monitor = new PadMonitor(new FakeSource(XInput(0)), new FakeSource(Wgi("ds", PadFamilies.Sony), Wgi("pro", PadFamilies.Nintendo)), activity, Serilog.Core.Logger.None);
        var seen = new List<PadFamily>();
        monitor.Changed += s => seen.Add(s.Family);
        monitor.Refresh();
        Assert.Equal(PadFamily.Xbox, monitor.Current.Family); // player 1 before any press

        activity.LastUsedPad = "ds";
        Assert.True(monitor.NoteActivity());
        Assert.Equal(PadFamily.PlayStation, monitor.Current.Family);
        Assert.False(monitor.NoteActivity()); // the same pad again: nothing new

        activity.LastUsedPad = "pro";
        monitor.NoteActivity();
        Assert.Equal(PadFamily.Switch, monitor.Current.Family);

        activity.LastUsedPad = "xinput:0";
        monitor.NoteActivity();
        Assert.Equal(PadFamily.Xbox, monitor.Current.Family);
        Assert.Equal([PadFamily.Xbox, PadFamily.PlayStation, PadFamily.Switch, PadFamily.Xbox], seen);
    }

    [Fact]
    public void When_the_pad_in_use_leaves_player_one_s_family_shows()
    {
        var glyphs = new PadGlyphs();
        var ds = Wgi("ds", PadFamilies.Sony) with { Player = 2 };
        var pro = Wgi("pro", PadFamilies.Nintendo) with { Player = 1 };
        glyphs.Update([pro, ds], "ds");
        Assert.Equal(PadFamily.PlayStation, glyphs.Family);
        glyphs.Update([pro], "ds");
        Assert.Equal(PadFamily.Switch, glyphs.Family);
    }

    [Fact]
    public void With_no_pad_the_last_glyphs_stay()
    {
        var glyphs = new PadGlyphs();
        glyphs.Update([Wgi("ds", PadFamilies.Sony) with { Player = 1 }], null);
        Assert.False(glyphs.Update([], "ds"));
        Assert.Equal(PadFamily.PlayStation, glyphs.Family);
    }

    [Fact]
    public void The_combined_reader_says_which_source_was_pressed_last()
    {
        var a = new FakeActivity { LastUsedPad = "xinput:0", LastUsedAt = 100 };
        var b = new FakeActivity { LastUsedPad = "ds", LastUsedAt = 200 };
        var pads = new CombinedGamepad(new ActivityPad(a), new ActivityPad(b));
        Assert.Equal("ds", pads.LastUsedPad);
        a.LastUsedAt = 300;
        Assert.Equal("xinput:0", pads.LastUsedPad);
    }

    private sealed class ActivityPad(FakeActivity activity) : IGamepad, IPadActivity
    {
        public GamepadState Read() => GamepadState.None;
        public string? LastUsedPad => activity.LastUsedPad;
        public long LastUsedAt => activity.LastUsedAt;
    }
}

using Couch.Core.Input;

namespace Couch.Tests.Input;

/// <summary>A Bluetooth Xbox pad's battery is Windows' Bluetooth figure, not the 10 % Windows.Gaming.Input always gives.</summary>
public class BluetoothBatteriesTests
{
    private const ushort XboxPad = 0x0B13;
    private const long Settled = BluetoothBatteries.SettleMs;

    private sealed class FakeBluetooth(params BluetoothBattery[] found) : IBluetoothBatterySource
    {
        public BluetoothBattery[] Found { get; set; } = found;
        public int Reads { get; private set; }

        public IReadOnlyList<BluetoothBattery> Read()
        {
            Reads++;
            return Found;
        }
    }

    /// <summary>The report a Bluetooth Xbox pad gave on 2026-12-16 with fresh batteries.</summary>
    private static readonly PadBattery StandIn = PadBatteryRules.FromReport(100, 1000, PadBatteryRules.StatusDischarging);

    private static PadInfo Pad(string id = "wgi:a", ushort vendor = PadFamilies.Microsoft, PadBattery? battery = null, PadLink link = PadLink.Wireless) =>
        new(id, PadSource.GamingInput, PadFamilies.FromVendor(vendor) ?? PadFamily.Xbox, "pad", link, battery ?? StandIn, VendorId: vendor, ProductId: XboxPad);

    private static BluetoothBattery Says(int percent) => new(PadFamilies.Microsoft, XboxPad, percent);

    [Fact]
    public void The_bluetooth_figure_replaces_the_stand_in()
    {
        var b = new BluetoothBatteries(new FakeBluetooth(Says(100)));
        b.Apply([Pad()], 0);
        var battery = b.Apply([Pad()], Settled)[0].Battery;
        Assert.Equal(100, battery.Percent);
        Assert.False(battery.IsLow);
    }

    [Fact]
    public void A_pad_that_is_really_low_is_still_low()
    {
        var b = new BluetoothBatteries(new FakeBluetooth(Says(12)));
        b.Apply([Pad()], 0);
        Assert.True(b.Apply([Pad()], Settled)[0].Battery.IsLow);
    }

    [Fact]
    public void After_a_battery_change_the_old_figure_is_never_shown()
    {
        var bt = new FakeBluetooth(Says(8));
        var b = new BluetoothBatteries(bt);
        b.Apply([Pad()], 0);
        Assert.Equal(8, b.Apply([Pad()], Settled)[0].Battery.Percent);
        b.Apply([], 20_000); // the batteries are out
        Assert.Equal(PadBattery.Unknown, b.Apply([Pad()], 60_000)[0].Battery); // back, Windows still keeps the old figure
        bt.Found = [Says(100)];
        Assert.Equal(PadBattery.Unknown, b.Apply([Pad()], 64_000)[0].Battery);
        Assert.Equal(100, b.Apply([Pad()], 60_000 + Settled)[0].Battery.Percent);
    }

    [Fact]
    public void The_stand_in_alone_is_unknown_not_low()
    {
        var b = new BluetoothBatteries(new FakeBluetooth());
        b.Apply([Pad()], 0);
        Assert.Equal(PadBattery.Unknown, b.Apply([Pad()], Settled)[0].Battery);
    }

    [Fact]
    public void Two_pads_of_the_same_model_cannot_be_told_apart()
    {
        var b = new BluetoothBatteries(new FakeBluetooth(Says(100), Says(20)));
        b.Apply([Pad("wgi:a"), Pad("wgi:b")], 0);
        Assert.All(b.Apply([Pad("wgi:a"), Pad("wgi:b")], Settled), p => Assert.Equal(PadBattery.Unknown, p.Battery));
    }

    [Fact]
    public void Other_reports_and_other_pads_stand()
    {
        var real = PadBatteryRules.FromReport(600, 1000, PadBatteryRules.StatusDischarging);
        var b = new BluetoothBatteries(new FakeBluetooth());
        PadInfo[] pads = [Pad("wgi:adapter", battery: real), Pad("wgi:ds", PadFamilies.Sony), Pad("wgi:usb", link: PadLink.Wired)];
        b.Apply(pads, 0);
        Assert.Equal(pads, b.Apply(pads, Settled));
    }

    [Fact]
    public void Windows_is_asked_every_ten_seconds_not_on_every_look()
    {
        var bt = new FakeBluetooth(Says(100));
        var b = new BluetoothBatteries(bt);
        for (long now = 0; now < 20_000; now += 1000) b.Apply([Pad()], now);
        Assert.Equal(2, bt.Reads);
    }
}

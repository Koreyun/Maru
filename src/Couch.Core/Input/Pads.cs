using System.Globalization;

namespace Couch.Core.Input;

/// <summary>Where a pad was seen: XInput (Xbox pads, the shell's input) or Windows.Gaming.Input (every pad, read for status).</summary>
public enum PadSource
{
    XInput,
    GamingInput,
}

/// <summary>How a pad is connected, as far as Windows says.</summary>
public enum PadLink
{
    Unknown,
    Wired,
    Wireless,
}

/// <summary>A pad's charge in the four steps XInput reports (Windows.Gaming.Input's percent is put into the same steps).</summary>
public enum BatteryLevel
{
    Unknown,
    Empty,
    Low,
    Medium,
    Full,
}

/// <summary>A pad's battery: the step, the percent when Windows gives one, and whether it is charging.</summary>
public sealed record PadBattery(BatteryLevel Level, int? Percent = null, bool Charging = false)
{
    public static readonly PadBattery Unknown = new(BatteryLevel.Unknown);

    /// <summary>The report was the 100 of 1000 mWh Windows.Gaming.Input gives a Bluetooth Xbox pad whatever its charge (BluetoothBatteries).</summary>
    public bool StandIn { get; init; }

    /// <summary>Low enough to say so: Low or Empty, and not on the charger.</summary>
    public bool IsLow => Level is BatteryLevel.Low or BatteryLevel.Empty && !Charging;
}

/// <summary>
/// One connected pad as the status shows it. <see cref="Id"/> stays the same while it is
/// connected ("xinput:0", or Windows.Gaming.Input's own id), so a warning is given once per pad.
/// <see cref="Player"/> is set by <see cref="PadRoster"/> (1 and up).
/// </summary>
public sealed record PadInfo(
    string Id,
    PadSource Source,
    PadFamily Family,
    string Name,
    PadLink Link,
    PadBattery Battery,
    int? XInputSlot = null,
    ushort VendorId = 0,
    ushort ProductId = 0)
{
    public int Player { get; init; }

    /// <summary>The battery is worth showing: a pad on its own battery whose level is known (never for a wired pad).</summary>
    public bool ShowsBattery => Link != PadLink.Wired && Battery.Level != BatteryLevel.Unknown;

    /// <summary>One line for the log: family, name, link, battery, player.</summary>
    public string Describe() =>
        FormattableString.Invariant($"{Id} {Family} \"{Name}\" vid={VendorId:X4} pid={ProductId:X4} link={Link} battery={Battery.Level}") +
        (Battery.Percent is { } p ? FormattableString.Invariant($" {p}%") : "") + (Battery.Charging ? " charging" : "") +
        (Player > 0 ? FormattableString.Invariant($" player {Player}") : "");
}

/// <summary>
/// The pad's family from its USB vendor ID: Microsoft (045E) Xbox, Sony (054C) PlayStation,
/// Nintendo (057E) Switch. Any other maker is null: an XInput pad then counts as Xbox (it speaks
/// XInput, so its buttons are in Xbox places). Also reads the IDs out of Windows' instance IDs,
/// USB ("VID_054C&amp;PID_0CE6") and Bluetooth ("VID&amp;0002054C_PID&amp;0CE6").
/// </summary>
public static class PadFamilies
{
    public const ushort Microsoft = 0x045E;
    public const ushort Sony = 0x054C;
    public const ushort Nintendo = 0x057E;

    public static PadFamily? FromVendor(ushort vendorId) => vendorId switch
    {
        Microsoft => PadFamily.Xbox,
        Sony => PadFamily.PlayStation,
        Nintendo => PadFamily.Switch,
        _ => null,
    };

    /// <summary>The vendor and product IDs in a Windows instance or hardware ID, or null when it has none.</summary>
    public static (ushort Vendor, ushort Product)? IdsOf(string instanceId)
    {
        string s = instanceId.ToUpperInvariant();
        // USB and most HID: VID_054C&PID_0CE6.
        if (Hex(s, "VID_", 4) is { } v && Hex(s, "PID_", 4) is { } p) return (v, p);
        // Bluetooth HID: VID&0002054C_PID&0CE6 (the 0002 says "a USB vendor ID").
        if (Hex(s, "VID&", 8) is { } bv && Hex(s, "PID&", 4) is { } bp) return ((ushort)(bv & 0xFFFF), bp);
        return null;
    }

    /// <summary>The family named by an instance ID, or null.</summary>
    public static PadFamily? FromInstanceId(string instanceId) => IdsOf(instanceId) is { } ids ? FromVendor(ids.Vendor) : null;

    /// <summary>
    /// A plain name for a pad: the model when it is one we know (DualSense, DualShock 4, the Switch
    /// Pro Controller), else the family's ("PlayStation controller"). Never a logo, only words.
    /// </summary>
    public static string NameOf(PadFamily family, ushort productId) => (family, productId) switch
    {
        (PadFamily.PlayStation, 0x0CE6) => "DualSense",
        (PadFamily.PlayStation, 0x0DF2) => "DualSense Edge",
        (PadFamily.PlayStation, 0x05C4 or 0x09CC or 0x0BA0) => "DualShock 4",
        (PadFamily.Switch, 0x2009) => "Switch Pro Controller",
        (PadFamily.Switch, 0x2006) => "Joy-Con (L)",
        (PadFamily.Switch, 0x2007) => "Joy-Con (R)",
        (PadFamily.PlayStation, _) => "PlayStation controller",
        (PadFamily.Switch, _) => "Switch controller",
        _ => "Xbox controller",
    };

    private static ushort? Hex(string s, string key, int digits)
    {
        int at = s.IndexOf(key, StringComparison.Ordinal);
        if (at < 0 || at + key.Length + digits > s.Length) return null;
        var part = s.AsSpan(at + key.Length, digits);
        return uint.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value) ? (ushort)(value & 0xFFFF) : null;
    }
}

/// <summary>
/// Battery readings into <see cref="PadBattery"/>: XInput's type and level (XInputGetBatteryInformation)
/// and Windows.Gaming.Input's BatteryReport (milliwatt-hours and a status). A percent is put into
/// XInput's steps with the thresholds below, so both sources mean the same by "low".
/// </summary>
public static class PadBatteryRules
{
    /// <summary>At or below this percent the battery is Empty.</summary>
    public const int EmptyAtOrBelow = 5;

    /// <summary>At or below this percent the battery is Low (the toast's threshold).</summary>
    public const int LowAtOrBelow = 20;

    /// <summary>At or below this percent the battery is Medium; above it, Full.</summary>
    public const int MediumAtOrBelow = 70;

    // XINPUT_BATTERY_INFORMATION's values (xinput.h).
    public const byte XInputTypeDisconnected = 0x00, XInputTypeWired = 0x01, XInputTypeAlkaline = 0x02, XInputTypeNimh = 0x03, XInputTypeUnknown = 0xFF;

    // Windows.System.Power.BatteryStatus.
    public const int StatusNotPresent = 0, StatusDischarging = 1, StatusIdle = 2, StatusCharging = 3;

    public static BatteryLevel LevelOf(int percent) => percent switch
    {
        <= EmptyAtOrBelow => BatteryLevel.Empty,
        <= LowAtOrBelow => BatteryLevel.Low,
        <= MediumAtOrBelow => BatteryLevel.Medium,
        _ => BatteryLevel.Full,
    };

    /// <summary>XInput's battery type and level (BATTERY_LEVEL_EMPTY 0 to FULL 3) as a link and a battery.</summary>
    public static (PadLink Link, PadBattery Battery) FromXInput(byte type, byte level) => type switch
    {
        XInputTypeWired => (PadLink.Wired, PadBattery.Unknown),
        XInputTypeAlkaline or XInputTypeNimh => (PadLink.Wireless, new PadBattery(level switch
        {
            0 => BatteryLevel.Empty,
            1 => BatteryLevel.Low,
            2 => BatteryLevel.Medium,
            _ => BatteryLevel.Full,
        })),
        _ => (PadLink.Unknown, PadBattery.Unknown),
    };

    /// <summary>
    /// A BatteryReport: the remaining and full charge (either may be missing) and the status.
    /// No battery, or no numbers, is Unknown; Charging is kept so a pad on the charger is not "low".
    /// </summary>
    public static PadBattery FromReport(int? remainingMwh, int? fullMwh, int status)
    {
        if (status == StatusNotPresent || remainingMwh is not { } remaining || fullMwh is not { } full || full <= 0) return PadBattery.Unknown;
        int percent = (int)Math.Round(Math.Clamp(remaining * 100.0 / full, 0, 100));
        return new PadBattery(LevelOf(percent), percent, status == StatusCharging) { StandIn = remaining == 100 && full == 1000 };
    }

    /// <summary>The words for a battery ("80%", "Low", "Charging"), as the quick menu and Settings say it.</summary>
    public static string Words(PadInfo pad)
    {
        if (pad.Link == PadLink.Wired) return "Wired";
        var b = pad.Battery;
        if (b.Level == BatteryLevel.Unknown) return "Battery unknown";
        string level = b.Percent is { } p ? FormattableString.Invariant($"{p}%") : b.Level switch
        {
            BatteryLevel.Empty => "Almost empty",
            BatteryLevel.Low => "Low",
            BatteryLevel.Medium => "Half full",
            _ => "Full",
        };
        if (b.Percent is not null && b.IsLow) level += ", low";
        return b.Charging ? level + ", charging" : level;
    }
}

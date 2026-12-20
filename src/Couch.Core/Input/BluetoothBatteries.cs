namespace Couch.Core.Input;

/// <summary>A connected Bluetooth LE pad's charge as Windows' Bluetooth settings show it, in percent.</summary>
public sealed record BluetoothBattery(ushort VendorId, ushort ProductId, int Percent);

/// <summary>Reads the connected Bluetooth LE pads' charge. Read only: nothing is written to a pad.</summary>
public interface IBluetoothBatterySource
{
    IReadOnlyList<BluetoothBattery> Read();
}

/// <summary>
/// The battery of an Xbox pad over Bluetooth (setting PadBluetoothBattery). Windows.Gaming.Input
/// answers 100 of 1000 mWh for these pads whatever their charge is: 10 % in every reading Maru
/// logged from 2026-11-19 to 2026-12-16, fresh batteries included, while the pad's own figure in
/// Windows' Bluetooth settings said 100 %. So the Bluetooth figure is used when exactly one
/// connected pad has the same IDs, and the stand-in report counts as unknown, never as low.
/// Windows keeps a pad's last figure while it is away and asks again a few seconds after it
/// comes back, so a pad just connected is unknown until <see cref="SettleMs"/> have passed:
/// otherwise new batteries would be greeted with the old ones' "low".
/// </summary>
public sealed class BluetoothBatteries(IBluetoothBatterySource source)
{
    /// <summary>How long after a pad connects its kept figure is not trusted (Windows took 4 s on 2026-12-16).</summary>
    public const long SettleMs = 10_000;

    /// <summary>How often Windows is asked again; the charge moves slowly and the pads are listed every second.</summary>
    public const long ReadEveryMs = 10_000;

    private readonly Dictionary<string, long> _since = new(StringComparer.Ordinal);
    private IReadOnlyList<BluetoothBattery> _read = [];
    private long? _readAt;

    /// <summary>The same pads with the Xbox wireless ones' battery put right. <paramref name="now"/> is in milliseconds.</summary>
    public IReadOnlyList<PadInfo> Apply(IReadOnlyList<PadInfo> pads, long now)
    {
        foreach (var gone in _since.Keys.Where(k => pads.All(p => p.Id != k)).ToList()) _since.Remove(gone);
        foreach (var p in pads) _since.TryAdd(p.Id, now);
        if (!pads.Any(Covers)) return pads;

        if (_readAt is not { } last || now - last >= ReadEveryMs)
        {
            _read = source.Read();
            _readAt = now;
        }
        return [.. pads.Select(p => Covers(p) ? p with { Battery = For(p) } : p)];
    }

    private static bool Covers(PadInfo p) => p.VendorId == PadFamilies.Microsoft && p.Link != PadLink.Wired;

    private PadBattery For(PadInfo pad)
    {
        var same = _read.Where(b => b.VendorId == pad.VendorId && b.ProductId == pad.ProductId).ToList();
        if (same.Count == 1 && _readAt - _since[pad.Id] >= SettleMs)
            return new PadBattery(PadBatteryRules.LevelOf(same[0].Percent), same[0].Percent, pad.Battery.Charging);
        // Not a Bluetooth LE pad (the Xbox wireless adapter, say): its report stands unless it is the stand-in.
        return same.Count == 0 && !pad.Battery.StandIn ? pad.Battery : PadBattery.Unknown;
    }
}

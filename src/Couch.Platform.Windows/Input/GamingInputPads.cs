using Couch.Core.Input;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// Every pad Windows.Gaming.Input sees (RawGameController), read only: its family from the vendor
/// ID, its name, wired or wireless, and its battery report. This is how PlayStation and Switch
/// pads are found, which XInput does not see. <see cref="ReadPads"/> lists them again (the pad
/// status refreshes about once a second); <see cref="Read"/> reads the PlayStation and Switch
/// pads' buttons for navigation (RawPadMapping), never the Xbox ones, which XInput reads.
/// RawGameController is agile, so the list may be made on one thread and read on another.
/// Windows fills the list a moment after it is first asked, so the first look can be empty.
/// </summary>
public sealed class GamingInputPads : IPadSource, IGamepad, IPadActivity, IDisposable
{
    private sealed class Pad(nint raw, PadInfo info, RawButtonLabel[] labels, int buttons, int switches, int axes)
    {
        public nint Raw { get; } = raw;
        public PadInfo Info { get; } = info;
        public RawButtonLabel[] Labels { get; } = labels;
        public byte[] Buttons { get; } = new byte[buttons];
        public int[] Switches { get; } = new int[switches];
        public double[] Axes { get; } = new double[axes];
    }

    private readonly object _gate = new();
    private nint _statics;
    private List<Pad> _pads = [];
    private bool _disposed;
    private readonly BluetoothBatteries _bluetooth = new(new WindowsBluetoothBatteries());

    /// <summary>Read the PlayStation and Switch pads' buttons for navigation (setting PadNavigationBeyondXbox).</summary>
    public bool Navigation { get; set; } = true;

    /// <summary>Take a Bluetooth Xbox pad's battery from Windows' Bluetooth figure (setting PadBluetoothBattery); off: Windows.Gaming.Input's own.</summary>
    public bool BluetoothBattery { get; set; } = true;

    public string? LastUsedPad { get; private set; }

    public long LastUsedAt { get; private set; }

    public IReadOnlyList<PadInfo> ReadPads()
    {
        lock (_gate)
        {
            if (_disposed) return [];
            if (_statics == 0) _statics = WinRtGaming.Statics();
            var raws = WinRtGaming.Controllers(_statics);
            var next = new List<Pad>(raws.Count);
            foreach (var raw in raws)
            {
                try
                {
                    next.Add(Describe(raw));
                }
                catch (Exception)
                {
                    WinRtGaming.Release(raw); // a pad that left while it was being asked
                }
            }
            foreach (var old in _pads) WinRtGaming.Release(old.Raw);
            _pads = next;
            IReadOnlyList<PadInfo> infos = [.. next.Select(p => p.Info)];
            return BluetoothBattery ? _bluetooth.Apply(infos, Environment.TickCount64) : infos;
        }
    }

    private static Pad Describe(nint raw)
    {
        ushort vendor = WinRtGaming.VendorId(raw), product = WinRtGaming.ProductId(raw);
        // A maker we do not know is listed as Xbox here; PadRoster leaves those out (XInput has them).
        var family = PadFamilies.FromVendor(vendor) ?? PadFamily.Xbox;
        bool? wireless = WinRtGaming.IsWireless(raw);
        var link = wireless switch { true => PadLink.Wireless, false => PadLink.Wired, _ => PadLink.Unknown };
        var report = WinRtGaming.Battery(raw);
        var battery = report is { } r ? PadBatteryRules.FromReport(r.Remaining, r.Full, r.Status) : PadBattery.Unknown;
        string id = WinRtGaming.NonRoamableId(raw) is { Length: > 0 } nonRoamable ? "wgi:" + nonRoamable : $"wgi:{vendor:X4}:{product:X4}:{raw:X}";
        int buttons = Math.Clamp(WinRtGaming.ButtonCount(raw), 0, 64);
        int switches = Math.Clamp(WinRtGaming.SwitchCount(raw), 0, 8);
        int axes = Math.Clamp(WinRtGaming.AxisCount(raw), 0, 16);
        var labels = RawPadMapping.FallbackLabels(family,
            [.. Enumerable.Range(0, buttons).Select(i => (RawButtonLabel)WinRtGaming.ButtonLabel(raw, i))], buttons);
        var info = new PadInfo(id, PadSource.GamingInput, family, PadFamilies.NameOf(family, product), link, battery,
            VendorId: vendor, ProductId: product);
        return new Pad(raw, info, labels, buttons, switches, axes);
    }

    /// <summary>The PlayStation and Switch pads' buttons as the shell's button model (none: not connected).</summary>
    public GamepadState Read()
    {
        if (!Navigation) return GamepadState.None;
        lock (_gate)
        {
            var combined = GamepadState.None;
            foreach (var pad in _pads)
            {
                if (pad.Info.Family is not (PadFamily.PlayStation or PadFamily.Switch)) continue;
                if (!WinRtGaming.Reading(pad.Raw, pad.Buttons, pad.Switches, pad.Axes)) continue;
                var reading = new RawPadReading([.. pad.Buttons.Select(b => b != 0)], [.. pad.Switches.Select(s => (RawSwitchPosition)s)], pad.Axes);
                var state = RawPadMapping.Map(pad.Info.Family, pad.Labels, reading);
                if (RawPadMapping.InUse(state))
                {
                    LastUsedPad = pad.Info.Id;
                    LastUsedAt = Environment.TickCount64;
                }
                combined = CombinedGamepad.Combine(combined, state);
            }
            return combined;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var p in _pads) WinRtGaming.Release(p.Raw);
            _pads = [];
            WinRtGaming.Release(_statics);
            _statics = 0;
        }
    }
}

using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Input;

/// <summary>The pads as the status shows them, and whose button glyphs to draw.</summary>
public sealed record PadSnapshot(IReadOnlyList<PadInfo> Pads, PadFamily Family)
{
    public static readonly PadSnapshot Empty = new([], PadFamily.Xbox);

    /// <summary>Player numbers are shown only with more than one pad (one pad is simply "the controller").</summary>
    public bool ShowPlayers => Pads.Count > 1;

    /// <summary>The pads whose battery is worth an icon (on their own battery, level known).</summary>
    public IReadOnlyList<PadInfo> WithBattery => [.. Pads.Where(p => p.ShowsBattery)];
}

/// <summary>
/// Puts the two sources together into one list with player numbers. XInput is the source for
/// Xbox pads (and any pad that speaks XInput); Windows.Gaming.Input adds the pads XInput cannot
/// see, PlayStation and Switch ones. Its other pads are the same XInput pads seen again, so they
/// are left out, except for one thing: with exactly one XInput pad and exactly one Xbox pad in
/// Windows.Gaming.Input, they are the same pad, and its battery comes from there when XInput's
/// is unknown (a Bluetooth Xbox pad reports none through XInput).
/// Players: XInput pads by slot, then the others in the order they connected.
/// </summary>
public sealed class PadRoster
{
    private readonly Dictionary<string, long> _firstSeen = new(StringComparer.Ordinal);
    private long _order;

    public IReadOnlyList<PadInfo> Merge(IReadOnlyList<PadInfo> xinput, IReadOnlyList<PadInfo> gaming)
    {
        var xbox = gaming.Where(p => p.Family == PadFamily.Xbox).ToList();
        var others = gaming.Where(p => p.Family is PadFamily.PlayStation or PadFamily.Switch).ToList();
        foreach (var p in others) if (!_firstSeen.ContainsKey(p.Id)) _firstSeen[p.Id] = ++_order;
        foreach (var gone in _firstSeen.Keys.Where(k => others.All(p => p.Id != k)).ToList()) _firstSeen.Remove(gone);

        var list = new List<PadInfo>();
        var slots = xinput.OrderBy(p => p.XInputSlot ?? int.MaxValue).ToList();
        foreach (var pad in slots)
        {
            var p = pad;
            if (slots.Count == 1 && xbox.Count == 1 && p.Battery.Level == BatteryLevel.Unknown && p.Link != PadLink.Wired)
            {
                var twin = xbox[0];
                p = p with
                {
                    Link = twin.Link == PadLink.Unknown ? p.Link : twin.Link,
                    Battery = twin.Battery,
                    VendorId = twin.VendorId,
                    ProductId = twin.ProductId,
                };
            }
            list.Add(p);
        }
        list.AddRange(others.OrderBy(p => _firstSeen[p.Id]));
        return [.. list.Select((p, i) => p with { Player = i + 1 })];
    }
}

/// <summary>
/// "Controller battery is low", at most once per pad in a session: a pad is warned about the
/// first time it is seen low (Low or Empty, not charging), and never again until <see cref="Reset"/>.
/// </summary>
public sealed class LowBatteryWarner
{
    public const string Message = "Controller battery is low";

    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    /// <summary>The pads to warn about now (each only once).</summary>
    public IReadOnlyList<PadInfo> Due(IReadOnlyList<PadInfo> pads) =>
        [.. pads.Where(p => p.Link != PadLink.Wired && p.Battery.IsLow && _warned.Add(p.Id))];

    /// <summary>A new session: every pad may be warned about once again.</summary>
    public void Reset() => _warned.Clear();
}

/// <summary>
/// Whose glyphs to draw: the family of the pad pressed last while it is connected; with no such
/// pad, player 1's; with no pad at all, whatever was shown (a keyboard user keeps the last look).
/// </summary>
public sealed class PadGlyphs
{
    public PadFamily Family { get; private set; } = PadFamily.Xbox;

    /// <summary>Works the family out again; true when it changed.</summary>
    public bool Update(IReadOnlyList<PadInfo> pads, string? lastUsed)
    {
        var family = Family;
        if (lastUsed is not null && pads.FirstOrDefault(p => p.Id == lastUsed) is { } used) family = used.Family;
        else if (pads.Count > 0) family = pads.OrderBy(p => p.Player).First().Family;
        if (family == Family) return false;
        Family = family;
        return true;
    }
}

/// <summary>
/// The pads' status for the shell: reads every source (read only), merges them (PadRoster),
/// logs each pad that comes, goes or changes battery step, gives the low-battery warning once
/// (LowBatteryWarner) and follows the pad in use for the glyphs (PadGlyphs). Refresh on a
/// background timer; <see cref="NoteActivity"/> on every controller poll.
/// </summary>
public sealed class PadMonitor
{
    private readonly IPadSource? _xinput;
    private readonly IPadSource? _gaming;
    private readonly IPadActivity? _activity;
    private readonly ILogger _log;
    private readonly PadRoster _roster = new();
    private readonly PadGlyphs _glyphs = new();
    private readonly object _gate = new();
    private readonly HashSet<string> _failed = [];
    private string? _lastUsed;
    private bool _reported;

    public PadMonitor(IPadSource? xinput, IPadSource? gaming, IPadActivity? activity, ILogger log)
    {
        _xinput = xinput;
        _gaming = gaming;
        _activity = activity;
        _log = log;
    }

    public PadSnapshot Current { get; private set; } = PadSnapshot.Empty;

    public LowBatteryWarner Warner { get; } = new();

    /// <summary>
    /// The list or the glyph family changed, and once after the first read whatever it found
    /// (raised on the caller's thread). Without that first one, a shell started with no pad never
    /// heard "none" and kept its hints on (TV checks 2026-11-19: rc.11's "hints hidden with no
    /// controller" showed them on the TV).
    /// </summary>
    public event Action<PadSnapshot>? Changed;

    /// <summary>A pad dropped to low for the first time this session (raised on the caller's thread).</summary>
    public event Action<PadInfo>? LowBattery;

    /// <summary>Reads the sources again.</summary>
    public void Refresh()
    {
        var xinput = Read(_xinput, "xinput");
        var gaming = Read(_gaming, "Windows.Gaming.Input");
        PadSnapshot before, after;
        IReadOnlyList<PadInfo> due;
        lock (_gate)
        {
            before = Current;
            var pads = _roster.Merge(xinput, gaming);
            _glyphs.Update(pads, _lastUsed);
            after = new PadSnapshot(pads, _glyphs.Family);
            Current = after;
            due = Warner.Due(pads);
        }
        LogChanges(before, after);
        bool first = !_reported;
        _reported = true;
        if (first || !Same(before, after)) Changed?.Invoke(after);
        foreach (var pad in due)
        {
            _log.Line($"pads: {LowBatteryWarner.Message} ({pad.Describe()})");
            LowBattery?.Invoke(pad);
        }
    }

    /// <summary>A controller poll: the glyphs follow the pad pressed last. True when the family changed.</summary>
    public bool NoteActivity()
    {
        if (_activity?.LastUsedPad is not { } used || used == _lastUsed) return false;
        PadSnapshot after;
        lock (_gate)
        {
            _lastUsed = used;
            if (!_glyphs.Update(Current.Pads, used)) return false;
            after = Current = Current with { Family = _glyphs.Family };
        }
        _log.Line($"pads: button glyphs follow {used} ({after.Family})");
        Changed?.Invoke(after);
        return true;
    }

    private IReadOnlyList<PadInfo> Read(IPadSource? source, string name)
    {
        if (source is null) return [];
        try
        {
            var pads = source.ReadPads();
            _failed.Remove(name);
            return pads;
        }
        catch (Exception ex)
        {
            // Said once, not on every refresh; the status then shows what the other source sees.
            if (_failed.Add(name)) _log.Warning(ex, "pads: {Source} could not be read", name);
            return [];
        }
    }

    private void LogChanges(PadSnapshot before, PadSnapshot after)
    {
        foreach (var p in after.Pads)
        {
            var old = before.Pads.FirstOrDefault(b => b.Id == p.Id);
            if (old is null) _log.Line($"pads: connected {p.Describe()}");
            else if (old.Battery.Level != p.Battery.Level || old.Link != p.Link || old.Battery.Charging != p.Battery.Charging || old.Player != p.Player)
                _log.Line($"pads: changed {old.Describe()} -> {p.Describe()}");
        }
        foreach (var p in before.Pads.Where(b => after.Pads.All(a => a.Id != b.Id))) _log.Line($"pads: disconnected {p.Describe()}");
        if (before.Family != after.Family) _log.Line($"pads: button glyphs for {after.Family}");
    }

    private static bool Same(PadSnapshot a, PadSnapshot b) => a.Family == b.Family && a.Pads.SequenceEqual(b.Pads);
}

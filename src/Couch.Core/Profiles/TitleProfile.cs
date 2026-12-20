using System.Globalization;
using System.Text.Json.Serialization;
using Couch.Core.Displays;

namespace Couch.Core.Profiles;

/// <summary>
/// A game's or a film's own picture and sound (docs/FEATURE-RESEARCH.md item 10, X then "Picture
/// and sound"): the TV's resolution, its refresh rate, HDR on or off, and the sound device. Each
/// part is optional: null keeps the TV (or Windows) as it is. Applied before the title starts,
/// on the TV only and only in couch mode, and put back afterwards (TitleProfileSwitcher).
/// </summary>
public sealed record TitleProfile
{
    /// <summary>The TV's width and height while the title runs; null: the size it has.</summary>
    public int? Width { get; init; }
    public int? Height { get; init; }

    /// <summary>The refresh rate as people write it ("60", "23.976", "119.88"); null: the rate it has (at the new size, the same rate).</summary>
    public string? Rate { get; init; }

    /// <summary>HDR on (true) or off (false); null: as it is.</summary>
    public bool? Hdr { get; init; }

    /// <summary>Windows' ID of the sound device; null: the one couch mode uses.</summary>
    public string? AudioDeviceId { get; init; }

    /// <summary>The device's name when it was chosen (found by name when its ID changed, and shown when it is not connected).</summary>
    public string? AudioDeviceName { get; init; }

    public static readonly TitleProfile Empty = new();

    /// <summary>Nothing is set: the title plays as everything is.</summary>
    [JsonIgnore]
    public bool IsEmpty => Width is null && Height is null && RefreshRate is null && Hdr is null && AudioDeviceId is null;

    /// <summary>A size or a rate is set: the profile decides the TV's mode, so the film's refresh-rate match stands aside.</summary>
    [JsonIgnore]
    public bool SetsMode => (Width is > 0 && Height is > 0) || RefreshRate is not null;

    /// <summary>The rate as an exact fraction, or null (not set, or not a rate).</summary>
    [JsonIgnore]
    public RefreshRate? RefreshRate => Couch.Core.Displays.RefreshRate.Parse(Rate);

    /// <summary>"3840 x 2160", or null when the size is not set.</summary>
    [JsonIgnore]
    public string? SizeText => Width is > 0 && Height is > 0 ? $"{Width} x {Height}" : null;

    /// <summary>One line for the log and the sheet's subtitle: "3840 x 2160, 60 Hz, HDR off, sound: Receiver".</summary>
    public string Describe()
    {
        if (IsEmpty) return "as the TV is";
        var parts = new List<string>();
        if (SizeText is { } size) parts.Add(size);
        if (RefreshRate is { } r) parts.Add(r.Label + " Hz");
        if (Hdr is { } h) parts.Add(h ? "HDR on" : "HDR off");
        if (AudioDeviceId is not null) parts.Add("sound: " + (AudioDeviceName ?? AudioDeviceId));
        return string.Join(", ", parts);
    }

    public override string ToString() => Describe();
}

/// <summary>The keys titles are kept under: the same as Continue's ("game:steam:440", "film:12", "show:3").</summary>
public static class TitleKeys
{
    public static string Game(string gameId) => "game:" + gameId;
    public static string Film(long filmId) => "film:" + filmId.ToString(CultureInfo.InvariantCulture);
    public static string Show(long showId) => "show:" + showId.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Where the profiles are kept: library.db's title_profiles side table in the shell (Couch.Library
/// SqliteTitleProfiles, no schema change), memory in tests and screenshots.
/// </summary>
public interface ITitleProfiles
{
    /// <summary>The title's profile, or null when it has none.</summary>
    TitleProfile? Get(string key);

    /// <summary>Saves the title's profile; an empty one (or null) forgets it.</summary>
    void Set(string key, TitleProfile? profile);
}

/// <summary>Profiles kept in memory: tests, screenshots, and the stand-in when library.db cannot be opened.</summary>
public sealed class InMemoryTitleProfiles : ITitleProfiles
{
    private readonly Dictionary<string, TitleProfile> _all = new(StringComparer.OrdinalIgnoreCase);

    public TitleProfile? Get(string key) => _all.TryGetValue(key, out var p) ? p : null;

    public void Set(string key, TitleProfile? profile)
    {
        if (profile is null || profile.IsEmpty) _all.Remove(key);
        else _all[key] = profile;
    }
}

/// <summary>The pure rules: which mode a profile asks for, and whether it stands in for the refresh-rate match.</summary>
public static class TitleProfileRules
{
    /// <summary>
    /// The mode the profile asks for, from the TV's current mode and its list: the size it sets
    /// (else the current one) at the rate it sets (else the current rate). Null with the reason
    /// when nothing is asked, or the TV has no such mode (it is then left as it is).
    /// </summary>
    public static (DisplayMode? Mode, string Why) Target(TitleProfile profile, DisplayMode current, IReadOnlyList<DisplayMode> modes)
    {
        if (!profile.SetsMode) return (null, "the profile sets no size or rate");
        int w = profile.Width is > 0 && profile.Height is > 0 ? profile.Width.Value : current.Width;
        int h = profile.Width is > 0 && profile.Height is > 0 ? profile.Height!.Value : current.Height;
        var rate = profile.RefreshRate ?? current.Rate;
        var match = modes.FirstOrDefault(m => m.Width == w && m.Height == h && m.Rate.SameAs(rate));
        if (match is null)
        {
            var rates = modes.Where(m => m.Width == w && m.Height == h).Select(m => m.Rate.Label).Distinct().ToList();
            return (null, rates.Count == 0
                ? $"the TV has no {w}x{h} mode; it stays at {current}"
                : $"the TV has no {rate.Label} Hz at {w}x{h} (it has {string.Join(", ", rates)} Hz); it stays at {current}");
        }
        return (match, match.Width == current.Width && match.Height == current.Height && match.Rate.SameAs(current.Rate)
            ? $"the TV is already at {match}"
            : $"{current} -> {match}");
    }

    /// <summary>
    /// A film's own profile wins over matching the TV to the film (P8) when it sets a size or a
    /// rate; a profile with only HDR or sound leaves the match to do its work.
    /// </summary>
    public static bool OverridesRefreshMatch(TitleProfile? profile) => profile is { SetsMode: true };

    /// <summary>The sizes in the TV's list, biggest first (the sheet's Resolution list).</summary>
    public static IReadOnlyList<(int Width, int Height)> Sizes(IEnumerable<DisplayMode> modes) =>
        [.. modes.Select(m => (m.Width, m.Height)).Distinct().OrderByDescending(s => s.Width * s.Height).ThenByDescending(s => s.Width)];

    /// <summary>The rates the TV offers at a size (or at every size when none is given), lowest first (the sheet's Refresh rate list).</summary>
    public static IReadOnlyList<RefreshRate> Rates(IEnumerable<DisplayMode> modes, int? width = null, int? height = null) =>
        [.. modes.Where(m => width is null || (m.Width == width && m.Height == height)).Select(m => m.Rate)
            .DistinctBy(r => (r.Numerator, r.Denominator)).OrderBy(r => r.Hz)];

    /// <summary>
    /// What the sheet offers when the TV is not a screen now (at the desk): the usual 4K TV modes,
    /// so a profile can be set ahead; applying one still asks the driver first (CDS_TEST).
    /// </summary>
    public static IReadOnlyList<DisplayMode> UsualTvModes { get; } =
    [
        .. new[] { (3840, 2160), (2560, 1440), (1920, 1080) }.SelectMany(s => new[] { RefreshRate.Ntsc(24), RefreshRate.Whole(24), RefreshRate.Whole(50), RefreshRate.Ntsc(60), RefreshRate.Whole(60), RefreshRate.Whole(120) }
            .Select(r => new DisplayMode(s.Item1, s.Item2, r))),
    ];
}

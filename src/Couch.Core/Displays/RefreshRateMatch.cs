using System.Globalization;

namespace Couch.Core.Displays;

/// <summary>Why a refresh rate was chosen, best first.</summary>
public enum RefreshMatchKind
{
    /// <summary>The film's own rate (23.976 for 23.976).</summary>
    Exact,
    /// <summary>The film's rate without (or with) the NTSC 1000/1001 slow-down: 24 for 23.976, 23.976 for 24.</summary>
    NtscTwin,
    /// <summary>A whole multiple of the film's rate: 47.952 or 119.88 for 23.976, 50 for 25.</summary>
    Multiple,
    /// <summary>A whole multiple of the NTSC twin: 120 for 23.976.</summary>
    NtscTwinMultiple,
    /// <summary>Nothing fits: the TV keeps its rate.</summary>
    LeaveAlone,
}

/// <summary>What the rule may choose from (CouchSettings.Display.cs).</summary>
public sealed record RefreshMatchOptions(bool AllowMultiples = true, IReadOnlyList<RefreshRate>? Whitelist = null)
{
    public static readonly RefreshMatchOptions Default = new();

    public bool Allows(RefreshRate rate) => Whitelist is not { Count: > 0 } w || w.Any(rate.SameAs);
}

/// <summary>The rule's answer: the mode to use (null: leave the TV alone), why, and one line for the log.</summary>
public sealed record RefreshChoice(DisplayMode? Mode, RefreshMatchKind Kind, string Reason)
{
    /// <summary>A mode was chosen and it is not the one the TV shows now.</summary>
    public bool Change { get; init; }
}

/// <summary>
/// Which refresh rate the TV should use for a film, Kodi style ("Adjust display refresh rate",
/// xbmc/windowing/Resolution.cpp, FindResolutionFromWhitelist and RefreshWeight). Pure: from the
/// film's frame rate, the TV's current mode and its mode list.
/// <list type="number">
/// <item>A screen already at an exact multiple keeps it (119.88 Hz shows 23.976 evenly): a switch blanks an HDMI TV for seconds.</item>
/// <item>The film's exact rate (23.976 for 23.976, 25, 29.97, 50, 59.94).</item>
/// <item>Its NTSC twin at 1x: 24 for 23.976 when the TV has no 23.976 (a repeated frame every 42 s, instead of judder on every pan).</item>
/// <item>With multiples allowed: a whole multiple, the current rate if it is one (no switch), else the lowest (47.952, then 71.928, then 119.88 for 23.976; 50 for 25; 59.94 for 29.97).</item>
/// <item>Then a multiple of the twin the same way (120 for 23.976).</item>
/// <item>Otherwise the TV keeps its rate.</item>
/// </list>
/// Only modes at the current size count: the resolution never changes. A whitelist, when set,
/// limits the choice to its rates.
/// </summary>
public static class RefreshRateMatch
{
    /// <summary>Frame rates outside this range are not films (a still, a slideshow, a broken header): left alone.</summary>
    public const double LowestFps = 10, HighestFps = 125;

    /// <summary>The NTSC slow-down.</summary>
    private const double Ntsc = 1000.0 / 1001;

    public static RefreshChoice Choose(double? fps, DisplayMode current, IEnumerable<DisplayMode> modes, RefreshMatchOptions? options = null)
    {
        options ??= RefreshMatchOptions.Default;
        if (fps is not { } f || double.IsNaN(f) || f < LowestFps || f > HighestFps)
            return Leave($"the film's frame rate is {(fps is { } x && !double.IsNaN(x) ? Fps(x) : "unknown")}; the TV keeps {current.Rate}");

        // One candidate per rate, at the current size only, and only rates the whitelist allows.
        var rates = modes.Where(m => m.SameSize(current) && options.Allows(m.Rate))
            .Select(m => m.Rate).DistinctBy(r => (r.Numerator, r.Denominator)).OrderBy(r => r.Hz).ToList();
        if (rates.Count == 0)
            return Leave($"no mode at {current.Width}x{current.Height}{(options.Whitelist is { Count: > 0 } ? " is on the whitelist" : "")}; the TV keeps {current.Rate}");

        // A screen already at an exact multiple shows the film evenly, so it keeps it: no switch,
        // and no HDMI resync that blanks the TV for seconds as the film starts and again as it ends
        // (CouchTvRateForFilms puts the TV at 119.88 Hz for this).
        int already = (int)Math.Round(current.Rate.Hz / f);
        if (options.AllowMultiples && already >= 2 && current.Rate.Matches(already * f) && options.Allows(current.Rate) && rates.Any(current.Rate.SameAs))
            return Pick(current.Rate, current, RefreshMatchKind.Multiple, $"{current.Rate} is {already} x the film's {Rate(f)}");

        // 1. the film's own rate
        if (rates.FirstOrDefault(r => r.Matches(f)) is { Denominator: > 0 } exact)
            return Pick(exact, current, RefreshMatchKind.Exact, $"{exact} is the film's own rate");

        // 2. its NTSC twin at 1x (24 for 23.976, 23.976 for 24)
        double twin = Twin(f);
        if (twin > 0 && rates.FirstOrDefault(r => r.Matches(twin)) is { Denominator: > 0 } near)
            return Pick(near, current, RefreshMatchKind.NtscTwin, $"{near} is the film's rate {(near.IsNtsc ? "with" : "without")} the NTSC slow-down (0.1 % off); no {Rate(f)} mode");

        if (!options.AllowMultiples)
            return Leave($"no {Rate(f)} or {Rate(twin)} mode at {current.Width}x{current.Height}, and multiples are off (RefreshMatchAllowMultiples); the TV keeps {current.Rate}");

        // 3. the lowest whole multiple of the film's rate, then 4. of its twin
        if (Multiples(rates, f, current.Rate).FirstOrDefault() is { K: > 0 } m)
            return Pick(m.Rate, current, RefreshMatchKind.Multiple, $"{m.Rate} is {m.K} x the film's {Rate(f)}");
        if (twin > 0 && Multiples(rates, twin, current.Rate).FirstOrDefault() is { K: > 0 } tm)
            return Pick(tm.Rate, current, RefreshMatchKind.NtscTwinMultiple, $"{tm.Rate} is {tm.K} x {Rate(twin)}, the film's rate {(tm.Rate.IsNtsc ? "with" : "without")} the NTSC slow-down");

        return Leave($"no mode at {current.Width}x{current.Height} fits {Fps(f)} ({string.Join(", ", rates.Select(r => r.Label))} Hz); the TV keeps {current.Rate}");
    }

    /// <summary>
    /// The TV rate most films need no switch at: a multiple of both 23.976 and 29.97 (119.88 or
    /// 239.76 Hz), which the rule above keeps for a 23.976, 29.97 or 59.94 film. At the current
    /// size, the one nearest the current rate. Null when the TV has none or is already at one.
    /// </summary>
    public static DisplayMode? FilmFriendly(DisplayMode current, IEnumerable<DisplayMode> modes)
    {
        static bool Fits(RefreshRate r) => r.Hz > 100 && r.Matches(Math.Round(r.Hz / (24 * Ntsc)) * 24 * Ntsc)
                                           && r.Matches(Math.Round(r.Hz / (30 * Ntsc)) * 30 * Ntsc);
        if (Fits(current.Rate)) return null;
        return modes.Where(m => m.SameSize(current) && Fits(m.Rate))
            .OrderBy(m => Math.Abs(m.Rate.Hz - current.Rate.Hz)).FirstOrDefault();
    }

    /// <summary>
    /// The rates that are whole multiples (2x and up) of <paramref name="fps"/>: the current rate
    /// first when it is one (a 240 Hz screen already shows 24 fps evenly: no switch), then the
    /// lowest multiple (Kodi's RefreshWeight: 30 fps is better at 60 Hz than at 120 Hz).
    /// </summary>
    private static IEnumerable<(RefreshRate Rate, int K)> Multiples(List<RefreshRate> rates, double fps, RefreshRate current) =>
        rates.Select(r => (Rate: r, K: (int)Math.Round(r.Hz / fps)))
            .Where(x => x.K >= 2 && x.Rate.Matches(x.K * fps))
            .OrderBy(x => x.Rate.SameAs(current) ? 0 : 1).ThenBy(x => x.K);

    /// <summary>23.976 -> 24, 24 -> 23.976; 25 has no twin a TV would list, but asking does no harm.</summary>
    private static double Twin(double fps)
    {
        var r = RefreshRate.FromHz(fps);
        if (r.IsNtsc) return r.Numerator / 1000.0;
        if (r.Denominator == 1) return r.Numerator * Ntsc;
        return 0;
    }

    private static RefreshChoice Pick(RefreshRate rate, DisplayMode current, RefreshMatchKind kind, string why)
    {
        var mode = current with { Rate = rate };
        bool change = !rate.SameAs(current.Rate);
        return new(mode, kind, change ? $"{why}: {current.Rate} -> {rate}" : $"{why}; the TV is already at {current.Rate}") { Change = change };
    }

    private static RefreshChoice Leave(string why) => new(null, RefreshMatchKind.LeaveAlone, why);

    private static string Rate(double hz) => RefreshRate.FromHz(hz).Label;

    private static string Fps(double fps) => fps.ToString("0.###", CultureInfo.InvariantCulture) + " fps";
}

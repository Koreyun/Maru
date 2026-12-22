using System.Globalization;

namespace Couch.Core.Support;

/// <summary>
/// The time of day on Maru's screens, the way a console says it:
/// "Ends at 10:42 PM" in the player and on a film's page (setting ShowEndTime), and
/// "9:42 PM · Playing for 1 h 12 min" in the quick menu (setting QuickMenuShowsTime). The clock
/// follows Windows' own short time format (12 or 24 hours), never with seconds.
/// </summary>
public static class ClockWords
{
    /// <summary>
    /// When something with <paramref name="remaining"/> left ends if it plays on now, at
    /// <paramref name="speed"/> (1.5: a 30-minute remainder ends in 20 minutes). A speed of 0 or
    /// less counts as 1.
    /// </summary>
    public static DateTime EndsAt(DateTime localNow, TimeSpan remaining, double speed = 1)
    {
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        if (!(speed > 0) || double.IsInfinity(speed)) speed = 1;
        return localNow + TimeSpan.FromTicks((long)(remaining.Ticks / speed));
    }

    /// <summary>
    /// How much of a film is left to watch from <paramref name="from"/>: up to where its end credits
    /// start when that is known, else to the end of the file. Credits said to start in the first half,
    /// past the end, or already reached do not count.
    /// </summary>
    public static TimeSpan LeftToWatch(TimeSpan length, TimeSpan from, TimeSpan? creditsStart) =>
        (creditsStart is { } c && c > from && c < length && c >= length / 2 ? c : length) - from;

    /// <summary>How far a new end must move from the one shown before the shown one follows (<see cref="Steady"/>).</summary>
    public static readonly TimeSpan EndTolerance = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The end to show: the one already shown while the new one is within <see cref="EndTolerance"/>
    /// of it, so the player's position arriving a little early or late never flips the minute back
    /// and forth near a boundary; a skip or a scrub (10 s and more) moves it at once.
    /// </summary>
    public static DateTime Steady(DateTime? shown, DateTime candidate) =>
        shown is { } s && (candidate - s).Duration() < EndTolerance ? s : candidate;

    /// <summary>"Ends at 10:42 PM" (or "Ends at 22:42"), the minute rounded up so it never ends "early".</summary>
    public static string EndsAtWords(DateTime end, CultureInfo? culture = null) => "Ends at " + Time(RoundUpToMinute(end), culture);

    /// <summary>The time alone, for a film's page ("10:42 PM" under "Ends at"): null with nothing left (or no length known).</summary>
    public static string? EndsAtTime(DateTime localNow, TimeSpan? remaining, double speed = 1, CultureInfo? culture = null) =>
        remaining is { } r && r > TimeSpan.Zero ? Time(RoundUpToMinute(EndsAt(localNow, r, speed)), culture) : null;

    /// <summary>The time of day in the culture's short time format, never with seconds: "9:42 PM", "21:42".</summary>
    public static string Time(DateTime t, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        string pattern = culture.DateTimeFormat.ShortTimePattern;
        // Some cultures (and Windows overrides) put seconds in the short pattern; a console clock never shows them.
        if (pattern.Contains('s'))
            pattern = System.Text.RegularExpressions.Regex.Replace(pattern, @"[:.]?s+", "").Trim();
        return t.ToString(pattern, culture);
    }

    /// <summary>"1 h 12 min", "48 min", "1 min" (under a minute counts as one).</summary>
    public static string Length(TimeSpan t)
    {
        int minutes = Math.Max(1, (int)Math.Floor(t.TotalMinutes));
        return minutes >= 60 ? (minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min") : $"{minutes} min";
    }

    /// <summary>
    /// The quick menu's line: "9:42 PM · Playing for 1 h 12 min" while a game started at
    /// <paramref name="gameStartedUtc"/> runs, else just the time.
    /// </summary>
    public static string QuickMenuLine(DateTime localNow, DateTime utcNow, DateTime? gameStartedUtc, CultureInfo? culture = null)
    {
        string time = Time(localNow, culture);
        if (gameStartedUtc is not { } started) return time;
        var playing = utcNow - started;
        return playing < TimeSpan.Zero ? time : $"{time} · Playing for {Length(playing)}";
    }

    /// <summary>A clock's redraw comes this long after the minute turns (a timer that fires a little early still lands in the new minute).</summary>
    public static readonly TimeSpan MinuteSlack = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// How long until a clock showing <paramref name="localNow"/> must redraw: just after the next
    /// minute begins (Home's clock, setting HomeShowsClock), never less than <see cref="MinuteSlack"/>.
    /// </summary>
    public static TimeSpan UntilNextMinute(DateTime localNow)
    {
        long rest = localNow.Ticks % TimeSpan.TicksPerMinute;
        return TimeSpan.FromTicks(TimeSpan.TicksPerMinute - rest) + MinuteSlack;
    }

    private static DateTime RoundUpToMinute(DateTime t)
    {
        long minute = TimeSpan.TicksPerMinute;
        long rest = t.Ticks % minute;
        return rest == 0 ? t : new DateTime(t.Ticks - rest + minute, t.Kind);
    }
}

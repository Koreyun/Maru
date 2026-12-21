using Couch.Core.Displays;

namespace Couch.Tests.Displays;

/// <summary>P8's rule (RefreshRateMatch) over mode lists like real TVs report them through Windows.</summary>
public class RefreshRateMatchTests
{
    // Windows' whole numbers: 23 = 23.976, 29 = 29.97, 59 = 59.94 (RefreshRate.FromWindows).
    private static List<DisplayMode> Tv(int width, int height, params int[] windowsHz) =>
        windowsHz.Select(hz => new DisplayMode(width, height, RefreshRate.FromWindows(hz))).ToList();

    /// <summary>The usual 4K TV over HDMI: every film rate, at 4K.</summary>
    private static readonly List<DisplayMode> Hisense =
    [
        .. Tv(3840, 2160, 23, 24, 25, 29, 30, 50, 59, 60),
        .. Tv(1920, 1080, 23, 24, 25, 29, 30, 50, 59, 60, 100, 119, 120),
    ];

    private static readonly DisplayMode At4k60 = new(3840, 2160, RefreshRate.Whole(60));

    private static string Pick(double? fps, IEnumerable<DisplayMode> modes, DisplayMode? current = null, RefreshMatchOptions? options = null) =>
        RefreshRateMatch.Choose(fps, current ?? At4k60, modes, options).Mode?.Rate.Label ?? "leave";

    [Theory]
    // fps from mpv          TV's whole rates at 4K           chosen
    [InlineData(23.976, new[] { 23, 24, 25, 29, 30, 50, 59, 60 }, "23.976")]
    [InlineData(23.976023976, new[] { 23, 24, 60 }, "23.976")]
    [InlineData(23.976, new[] { 24, 25, 50, 60 }, "24")]                 // no 23.976: its NTSC twin
    [InlineData(24.0, new[] { 23, 24, 60 }, "24")]
    [InlineData(24.0, new[] { 23, 60 }, "23.976")]                       // no 24: its twin
    [InlineData(25.0, new[] { 23, 24, 25, 50, 60 }, "25")]
    [InlineData(25.0, new[] { 24, 50, 60 }, "50")]                       // 2 x 25
    [InlineData(29.97, new[] { 23, 24, 29, 30, 59, 60 }, "29.97")]
    [InlineData(29.97, new[] { 24, 59, 60 }, "59.94")]                   // 2 x 29.97
    [InlineData(29.97, new[] { 24, 60 }, "60")]                          // 2 x 30, the twin
    [InlineData(30.0, new[] { 29, 30, 60 }, "60")]                       // the TV's 60 already shows 30 evenly: no switch
    [InlineData(50.0, new[] { 24, 25, 50, 60 }, "50")]
    [InlineData(50.0, new[] { 24, 60 }, "leave")]                        // nothing fits: the TV keeps 60
    [InlineData(59.94, new[] { 23, 24, 50, 59, 60 }, "59.94")]
    [InlineData(59.94, new[] { 24, 50, 60 }, "60")]
    [InlineData(60.0, new[] { 24, 50, 59, 60 }, "60")]
    [InlineData(23.976, new[] { 47, 60 }, "47.952")]                     // 2 x 23.976
    [InlineData(23.976, new[] { 48, 60 }, "48")]                         // 2 x 24, the twin
    [InlineData(23.976, new[] { 60, 119, 120 }, "119.88")]               // 5 x 23.976 before 5 x 24
    [InlineData(23.976, new[] { 60, 120 }, "120")]                       // 5 x 24
    [InlineData(23.976, new[] { 47, 119 }, "47.952")]                    // the lowest multiple first
    [InlineData(23.976, new[] { 50, 60 }, "leave")]                      // 60 is not a multiple: no 3:2 pulldown
    [InlineData(25.0, new[] { 50, 100 }, "50")]
    [InlineData(12.0, new[] { 24, 48, 50 }, "24")]                       // 2 x 12
    [InlineData(12.0, new[] { 24, 48, 60 }, "60")]                       // 60 is 5 x 12 already: kept
    public void Picks_the_rate_kodi_would(double fps, int[] windowsHz, string expected) =>
        Assert.Equal(expected, Pick(fps, Tv(3840, 2160, windowsHz)));

    [Fact]
    public void A_23_976_film_prefers_23_976_over_24_when_the_TV_has_both()
    {
        var c = RefreshRateMatch.Choose(23.976, At4k60, Hisense);
        Assert.Equal(RefreshRate.Ntsc(24), c.Mode!.Rate);
        Assert.Equal(RefreshMatchKind.Exact, c.Kind);
        Assert.Equal(23, c.Mode.Rate.WindowsHz);
        Assert.True(c.Change);
    }

    [Fact]
    public void A_23_976_film_takes_24_on_a_TV_without_23_976_and_says_why()
    {
        var c = RefreshRateMatch.Choose(23.976, At4k60, Tv(3840, 2160, 24, 50, 60));
        Assert.Equal(RefreshRate.Whole(24), c.Mode!.Rate);
        Assert.Equal(RefreshMatchKind.NtscTwin, c.Kind);
        Assert.Contains("NTSC", c.Reason);
    }

    [Fact]
    public void Never_changes_the_size_even_when_another_size_has_the_rate()
    {
        // 120 Hz exists only at 1080p: a 4K TV stays at 4K and keeps 60.
        var modes = Tv(3840, 2160, 60).Concat(Tv(1920, 1080, 24, 120)).ToList();
        var c = RefreshRateMatch.Choose(23.976, At4k60, modes);
        Assert.Null(c.Mode);
        Assert.Equal(RefreshMatchKind.LeaveAlone, c.Kind);
        // And at 1080p the 1080p modes are used.
        var at1080 = new DisplayMode(1920, 1080, RefreshRate.Whole(60));
        Assert.Equal(new DisplayMode(1920, 1080, RefreshRate.Whole(24)), RefreshRateMatch.Choose(23.976, at1080, modes).Mode);
    }

    [Fact]
    public void A_screen_already_at_a_multiple_keeps_it_rather_than_switching_to_a_lower_one()
    {
        // The LG's list on this PC (read-only enumeration, 2026-11-16): 240 Hz already shows 24 fps evenly.
        var lg = Tv(2560, 1440, 59, 144, 120, 100, 75, 60, 48, 240);
        var at240 = new DisplayMode(2560, 1440, RefreshRate.Whole(240));
        var c = RefreshRateMatch.Choose(24, at240, lg);
        Assert.Equal(at240, c.Mode);
        Assert.False(c.Change);
        // 23.976 at 240 is a twin multiple (10 x 24), like 48: 240 is kept.
        Assert.False(RefreshRateMatch.Choose(23.976, at240, lg).Change);
        // But an exact multiple beats a twin multiple: 47.952 shows 23.976 without a repeated frame.
        Assert.Equal(RefreshRate.Ntsc(48), RefreshRateMatch.Choose(23.976, at240, Tv(2560, 1440, 47, 240)).Mode!.Rate);
        // A TV at 119.88 Hz keeps it for a 23.976 film rather than take 24, 0.1 % off.
        var at119 = new DisplayMode(3840, 2160, RefreshRate.Ntsc(120));
        Assert.False(RefreshRateMatch.Choose(23.976, at119, Tv(3840, 2160, 24, 60, 119)).Change);
        // ... and over 23.976 itself: every frame shown 5 times is just as even, and no switch
        // means no HDMI resync, which blanks the TV for seconds as the film starts and ends.
        Assert.False(RefreshRateMatch.Choose(23.976, at119, Tv(3840, 2160, 23, 24, 60, 119)).Change);
        // A 25 fps film: 240 is not a multiple; the lowest that is.
        Assert.Equal(RefreshRate.Whole(75), RefreshRateMatch.Choose(25, at240, lg).Mode!.Rate);
    }

    [Fact]
    public void Already_at_the_right_rate_is_no_change()
    {
        var at24 = At4k60 with { Rate = RefreshRate.Ntsc(24) };
        var c = RefreshRateMatch.Choose(23.976, at24, Hisense);
        Assert.Equal(at24, c.Mode);
        Assert.False(c.Change);
        Assert.Contains("already", c.Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(1.0)]       // a still picture
    [InlineData(240.0)]     // a broken header
    [InlineData(double.NaN)]
    public void An_unknown_or_odd_frame_rate_leaves_the_TV_alone(double? fps) =>
        Assert.Equal("leave", Pick(fps, Hisense));

    [Fact]
    public void Multiples_off_means_only_the_rate_or_its_twin()
    {
        var off = new RefreshMatchOptions(AllowMultiples: false);
        Assert.Equal("leave", Pick(23.976, Tv(3840, 2160, 47, 60, 119, 120), options: off));
        Assert.Equal("leave", Pick(25.0, Tv(3840, 2160, 50, 60), options: off));
        Assert.Equal("24", Pick(23.976, Tv(3840, 2160, 24, 60), options: off));
        Assert.Contains("RefreshMatchAllowMultiples", RefreshRateMatch.Choose(25.0, At4k60, Tv(3840, 2160, 50, 60), off).Reason);
    }

    [Fact]
    public void The_whitelist_limits_the_choice_to_its_rates()
    {
        var only24and50 = new RefreshMatchOptions(Whitelist: [RefreshRate.Whole(24), RefreshRate.Whole(50)]);
        // 23.976 is on the TV but not allowed: its twin 24 is.
        Assert.Equal("24", Pick(23.976, Hisense, options: only24and50));
        // 25 is not allowed, 50 is.
        Assert.Equal("50", Pick(25.0, Hisense, options: only24and50));
        // 59.94 and 60 are not allowed and no multiple is: left alone.
        Assert.Equal("leave", Pick(59.94, Hisense, options: only24and50));
    }

    [Fact]
    public void A_whitelist_with_no_rate_the_TV_has_leaves_it_alone_and_says_so()
    {
        var c = RefreshRateMatch.Choose(23.976, At4k60, Hisense, new RefreshMatchOptions(Whitelist: [RefreshRate.Whole(144)]));
        Assert.Null(c.Mode);
        Assert.Contains("whitelist", c.Reason);
    }

    [Fact]
    public void An_empty_whitelist_allows_every_rate()
    {
        Assert.Equal("23.976", Pick(23.976, Hisense, options: new RefreshMatchOptions(Whitelist: [])));
    }

    // ---- the rates themselves ----

    [Theory]
    [InlineData(23, 24000, 1001, "23.976")]
    [InlineData(24, 24, 1, "24")]
    [InlineData(29, 30000, 1001, "29.97")]
    [InlineData(47, 48000, 1001, "47.952")]
    [InlineData(59, 60000, 1001, "59.94")]
    [InlineData(60, 60, 1, "60")]
    [InlineData(119, 120000, 1001, "119.88")]
    [InlineData(120, 120, 1, "120")]
    [InlineData(239, 240000, 1001, "239.76")]
    [InlineData(240, 240, 1, "240")]
    [InlineData(144, 144, 1, "144")]
    [InlineData(165, 165, 1, "165")]
    public void Windows_whole_numbers_mean_the_NTSC_rates(int windowsHz, int numerator, int denominator, string label)
    {
        var r = RefreshRate.FromWindows(windowsHz);
        Assert.Equal(new RefreshRate(numerator, denominator), r);
        Assert.Equal(label, r.Label);
        Assert.Equal(windowsHz, r.WindowsHz);
    }

    [Theory]
    [InlineData("23.976", 24000, 1001)]
    [InlineData("23.98", 24000, 1001)]
    [InlineData("24", 24, 1)]
    [InlineData("24p", 24, 1)]
    [InlineData("59.94 Hz", 60000, 1001)]
    [InlineData("50hz", 50, 1)]
    [InlineData(" 119.88 ", 120000, 1001)]
    public void Whitelist_entries_are_read_as_exact_rates(string text, int numerator, int denominator) =>
        Assert.Equal(new RefreshRate(numerator, denominator), RefreshRate.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("fast")]
    [InlineData("-24")]
    [InlineData("0")]
    public void Whitelist_entries_that_are_not_rates_are_null(string text) => Assert.Null(RefreshRate.Parse(text));

    [Fact]
    public void Rates_0_1_percent_apart_are_never_the_same()
    {
        Assert.False(RefreshRate.Whole(24).SameAs(RefreshRate.Ntsc(24)));
        Assert.False(RefreshRate.Whole(60).Matches(59.94));
        Assert.True(RefreshRate.Ntsc(24).Matches(23.976));
        Assert.True(RefreshRate.Ntsc(24).Matches(23.97)); // a measured rate (estimated-vf-fps)
    }
}

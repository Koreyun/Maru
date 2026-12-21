using Couch.Core.Displays;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Xunit;

namespace Couch.Tests.Displays;

/// <summary>
/// CouchTvRateForFilms: on a 120 Hz TV, couch mode runs at 119.88 Hz, which a 23.976, 29.97 or
/// 59.94 film fits, so the TV does not blank (an HDMI resync of a few seconds) as each film starts and ends.
/// </summary>
public class CouchTvRateTests
{
    private static readonly DisplayMode At100 = new(3840, 2160, RefreshRate.Whole(100));

    private static List<DisplayMode> LgModes() =>
        [.. FakeDisplayModes.Modes(3840, 2160, 24, 23, 25, 30, 29, 60, 59, 50, 120, 100, 75, 48, 119), .. FakeDisplayModes.Modes(1920, 1080, 119)];

    [Fact]
    public void A_120_Hz_TV_runs_at_119_88_which_23_976_and_29_97_films_fit_with_no_switch()
    {
        var friendly = RefreshRateMatch.FilmFriendly(At100, LgModes());
        Assert.NotNull(friendly);
        Assert.True(friendly!.Rate.SameAs(RefreshRate.Ntsc(120)));
        Assert.Equal(3840, friendly.Width);
        // The film rule then keeps it: no switch, so no blank.
        foreach (double fps in new[] { 24000 / 1001.0, 30000 / 1001.0, 60000 / 1001.0 })
            Assert.False(RefreshRateMatch.Choose(fps, friendly, LgModes()).Change);
        // A 25 fps film still switches (to 50, its multiple).
        Assert.True(RefreshRateMatch.Choose(25, friendly, LgModes()).Change);
    }

    [Fact]
    public void Already_at_119_88_or_with_no_such_mode_the_TV_is_left_alone()
    {
        Assert.Null(RefreshRateMatch.FilmFriendly(new(3840, 2160, RefreshRate.Ntsc(120)), LgModes()));
        Assert.Null(RefreshRateMatch.FilmFriendly(new(3840, 2160, RefreshRate.Whole(60)), FakeDisplayModes.Modes(3840, 2160, 23, 24, 50, 59, 60)));
        Assert.Null(RefreshRateMatch.FilmFriendly(new(3840, 2160, RefreshRate.Whole(120)), FakeDisplayModes.Modes(3840, 2160, 120, 100)));
    }

    [Fact]
    public void Entering_couch_mode_switches_only_the_TV_and_only_with_film_matching_on()
    {
        var w = new FakeWorld(TestPc.After(new CouchSettings { MatchRefreshRate = true }));
        w.Modes.Tv.Current = At100;
        w.Modes.Tv.Modes.Clear();
        w.Modes.Tv.Modes.AddRange(FakeDisplayModes.Modes(3840, 2160, 23, 24, 50, 59, 60, 100, 119, 120));
        var switcher = new RefreshRateSwitcher(() => w.Settings, () => w.Modes, () => true, w.Files, () => w.Paths.RefreshRate, w.Log);
        Assert.True(switcher.UseFilmFriendlyRate());
        Assert.True(w.Modes.Tv.Current.Rate.SameAs(RefreshRate.Ntsc(120)));
        var change = Assert.Single(w.Modes.Changes);
        Assert.StartsWith("apply HEC002F", change);
        Assert.False(w.Files.FileExists(w.Paths.RefreshRate)); // not a film's switch: nothing to put back per film

        var off = new FakeWorld(TestPc.After(new CouchSettings { MatchRefreshRate = false }));
        off.Modes.Tv.Current = At100;
        off.Modes.Tv.Modes.AddRange(FakeDisplayModes.Modes(3840, 2160, 119));
        var none = new RefreshRateSwitcher(() => off.Settings, () => off.Modes, () => true, off.Files, () => off.Paths.RefreshRate, off.Log);
        Assert.False(none.UseFilmFriendlyRate());
        Assert.Empty(off.Modes.Changes);

        var unwanted = new FakeWorld(TestPc.After(new CouchSettings { MatchRefreshRate = true, CouchTvRateForFilms = false }));
        unwanted.Modes.Tv.Current = At100;
        unwanted.Modes.Tv.Modes.AddRange(FakeDisplayModes.Modes(3840, 2160, 119));
        var kept = new RefreshRateSwitcher(() => unwanted.Settings, () => unwanted.Modes, () => true, unwanted.Files, () => unwanted.Paths.RefreshRate, unwanted.Log);
        Assert.False(kept.UseFilmFriendlyRate());
        Assert.Empty(unwanted.Modes.Changes);
    }
}

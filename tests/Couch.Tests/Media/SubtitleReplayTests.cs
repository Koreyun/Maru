using Couch.Media.Playback;

namespace Couch.Tests.Media;

/// <summary>"What did they say?": back 10 s with subtitles on, then the subtitles exactly as they were.</summary>
public sealed class SubtitleReplayTests
{
    private static MediaTrack Sub(int id, string lang, bool selected = false, bool forced = false, bool isDefault = false, string? title = null) =>
        new(id, TrackKind.Subtitle, title, lang, "subrip", isDefault, forced, false, selected, null);

    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static readonly List<MediaTrack> Tracks = [Sub(1, "eng", forced: true), Sub(2, "fre"), Sub(3, "eng"), Sub(4, "eng", title: "SDH")];

    [Fact]
    public void Off_it_goes_back_ten_seconds_shows_the_preferred_language_then_turns_them_off_again()
    {
        var r = new SubtitleReplay();
        var step = r.Press(S(600), Tracks, "fra", "eng");
        Assert.Equal(new SubtitleReplayStep(S(590), true, 2, "subtitles were off"), step);
        Assert.True(r.Active);

        Assert.Null(r.At(S(600))); // the player still says where it was until the seek lands
        Assert.Null(r.At(S(590)));
        Assert.Null(r.At(S(604.9)));
        var end = r.At(S(605));
        Assert.Equal(new SubtitleReplayStep(null, true, null, "past the replay"), end);
        Assert.False(r.Active);
        Assert.Null(r.At(S(700)));
    }

    [Fact]
    public void Automatic_language_picks_the_sounds_language_and_never_a_forced_track()
    {
        var r = new SubtitleReplay();
        Assert.Equal(3, r.Press(S(100), Tracks, "auto", "eng").TrackId);
        Assert.Equal(3, SubtitleReplay.Pick(Tracks, "none", "eng"));
        Assert.Equal(2, SubtitleReplay.Pick([Sub(1, "eng", forced: true), Sub(2, "fre")], "deu", "eng")); // any full track rather than forced
        Assert.Equal(1, SubtitleReplay.Pick([Sub(1, "eng", forced: true)], "eng", "eng"));
        Assert.Null(SubtitleReplay.Pick([], "eng", "eng"));
    }

    [Fact]
    public void With_only_forced_subtitles_on_it_returns_to_the_forced_track()
    {
        var tracks = Tracks.Select(t => t.Id == 1 ? t with { IsSelected = true } : t).ToList();
        var r = new SubtitleReplay();
        var step = r.Press(S(50), tracks, "eng", "eng");
        Assert.True(step.ChangeSubtitles);
        Assert.Equal(3, step.TrackId);
        r.At(S(40));
        Assert.Equal(new SubtitleReplayStep(null, true, 1, "past the replay"), r.At(S(56)));
    }

    [Fact]
    public void With_subtitles_already_on_it_only_goes_back_and_changes_nothing()
    {
        var tracks = Tracks.Select(t => t.Id == 2 ? t with { IsSelected = true } : t).ToList();
        var r = new SubtitleReplay();
        var step = r.Press(S(50), tracks, "eng", "eng");
        Assert.Equal(S(40), step.SeekTo);
        Assert.False(step.ChangeSubtitles);
        r.At(S(40));
        Assert.False(r.At(S(60))!.ChangeSubtitles);
    }

    [Fact]
    public void Near_the_start_it_goes_back_to_the_start()
    {
        var r = new SubtitleReplay();
        Assert.Equal(TimeSpan.Zero, r.Press(S(4), Tracks, "eng", "eng").SeekTo);
        Assert.Equal(S(15), r.Until);
    }

    [Fact]
    public void Pressed_again_it_goes_further_back_and_still_returns_to_the_first_state()
    {
        var r = new SubtitleReplay();
        r.Press(S(600), Tracks, "eng", "eng");
        r.At(S(592));
        var again = r.Press(S(593), [.. Tracks.Select(t => t.Id == 3 ? t with { IsSelected = true } : t)], "eng", "eng");
        Assert.Equal(S(583), again.SeekTo);
        Assert.False(again.ChangeSubtitles);
        Assert.Equal(S(605), r.Until); // the later of the two ends
        Assert.Null(r.At(S(593))); // not landed yet
        Assert.Null(r.At(S(583)));
        Assert.Equal(new SubtitleReplayStep(null, true, null, "past the replay"), r.At(S(605)));
    }

    [Fact]
    public void Ending_at_the_press_point_is_a_setting()
    {
        var r = new SubtitleReplay(new SubtitleReplayOptions { EndAtPressPoint = true });
        r.Press(S(600), Tracks, "eng", "eng");
        Assert.Null(r.At(S(600))); // before the seek lands: not the end yet
        Assert.Null(r.At(S(590)));
        Assert.Null(r.At(S(599.9)));
        Assert.True(r.At(S(600))!.ChangeSubtitles);
    }

    [Fact]
    public void A_jump_back_elsewhere_puts_the_subtitles_back_at_once()
    {
        var r = new SubtitleReplay();
        r.Press(S(600), Tracks, "eng", "eng");
        r.At(S(590));
        Assert.Equal("the film jumped back before the replay", r.At(S(300))!.Why);
        Assert.False(r.Active);
    }

    [Fact]
    public void Choosing_subtitles_by_hand_ends_it_without_putting_anything_back()
    {
        var r = new SubtitleReplay();
        r.Press(S(600), Tracks, "eng", "eng");
        r.Cancel();
        Assert.False(r.Active);
        Assert.Null(r.At(S(700)));
        Assert.Null(r.End("closed"));
    }

    [Fact]
    public void Ending_early_when_the_player_closes_puts_them_back()
    {
        var r = new SubtitleReplay();
        r.Press(S(600), Tracks, "eng", "eng");
        Assert.Equal(new SubtitleReplayStep(null, true, null, "closed"), r.End("closed"));
    }

    [Fact]
    public void A_file_without_subtitles_only_goes_back()
    {
        var r = new SubtitleReplay();
        var step = r.Press(S(600), [], "eng", "eng");
        Assert.Equal(S(590), step.SeekTo);
        Assert.False(step.ChangeSubtitles);
        Assert.Equal("this file has no subtitles: back only", step.Why);
    }
}

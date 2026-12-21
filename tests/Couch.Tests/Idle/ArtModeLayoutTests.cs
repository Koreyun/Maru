using Couch.Core.Idle;
using A = Couch.Core.Design.DesignTokens.ArtMode;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Idle;

/// <summary>
/// What art mode shows over time: one picture every 30 s, the slow pan that never shows an
/// edge, the corner text's drift against burn-in, and what it costs in frames.
/// </summary>
public class ArtModeLayoutTests
{
    [Fact]
    public void One_picture_every_hold_with_a_long_cross_fade()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), A.Hold);
        Assert.Equal(0, ArtModeLayout.SlideAt(TimeSpan.Zero));
        Assert.Equal(0, ArtModeLayout.SlideAt(TimeSpan.FromSeconds(29.9)));
        Assert.Equal(1, ArtModeLayout.SlideAt(TimeSpan.FromSeconds(30)));
        Assert.Equal(20, ArtModeLayout.SlideAt(TimeSpan.FromMinutes(10)));
        Assert.Equal(TimeSpan.FromSeconds(5), ArtModeLayout.IntoSlide(TimeSpan.FromSeconds(65)));
        // The fade is slow but well inside the hold, and the interface's motions stay short.
        Assert.InRange(A.CrossFade.Milliseconds, 1000, A.Hold.TotalMilliseconds / 10);
        Assert.DoesNotContain(A.CrossFade, T.Motion.All);
    }

    [Fact]
    public void The_pan_never_shows_an_edge_and_never_jumps_within_a_picture()
    {
        Assert.True(A.PanDistance / 2 <= ArtModeLayout.PanRoom, $"the pan ({A.PanDistance}) needs more room than the zoom gives ({ArtModeLayout.PanRoom} each side)");
        for (int slide = 0; slide < 4; slide++)
        {
            double last = ArtModeLayout.PanOffset(slide, TimeSpan.Zero);
            for (double s = 0.1; s <= A.Hold.TotalSeconds + A.CrossFade.Milliseconds / 1000; s += 0.1)
            {
                double x = ArtModeLayout.PanOffset(slide, TimeSpan.FromSeconds(s));
                Assert.InRange(Math.Abs(x), 0, ArtModeLayout.PanRoom);
                // One pan step (1/10 s) moves well under a pixel at 4K.
                Assert.True(Math.Abs(x - last) * T.ScaleAt4K < 0.5, $"slide {slide} moved {x - last} at {s} s");
                Assert.True(slide % 2 == 0 ? x <= last : x >= last, "a picture pans one way only");
                last = x;
            }
        }
        // Alternate pictures go the other way, so the screen does not drift one way all night.
        Assert.True(ArtModeLayout.PanOffset(0, A.Hold) < 0);
        Assert.True(ArtModeLayout.PanOffset(1, A.Hold) > 0);
    }

    [Fact]
    public void The_corner_text_moves_a_step_every_minute_and_changes_sides_every_quarter_hour()
    {
        var seen = new HashSet<ArtTextPlace>();
        var last = ArtModeLayout.TextAt(TimeSpan.Zero);
        Assert.Equal(new ArtTextPlace(ArtCorner.BottomLeft, 0, 0), last);
        var (maxIn, maxUp) = ArtModeLayout.MaxDrift;
        for (int minute = 1; minute <= 120; minute++)
        {
            var place = ArtModeLayout.TextAt(TimeSpan.FromMinutes(minute));
            // Never in the same place for more than a minute.
            Assert.NotEqual(last, place);
            Assert.InRange(place.In, 0, maxIn);
            Assert.InRange(place.Up, 0, maxUp);
            if (place.Corner == last.Corner)
            {
                // Within a corner each move is one small step, never a jump across.
                double moved = Math.Abs(place.In - last.In) + Math.Abs(place.Up - last.Up);
                Assert.Equal(A.ShiftStep, moved, 6);
            }
            seen.Add(place);
            last = place;
        }
        Assert.Equal(ArtCorner.BottomLeft, ArtModeLayout.TextAt(TimeSpan.FromMinutes(14)).Corner);
        Assert.Equal(ArtCorner.BottomRight, ArtModeLayout.TextAt(TimeSpan.FromMinutes(15)).Corner);
        Assert.Equal(ArtCorner.BottomLeft, ArtModeLayout.TextAt(TimeSpan.FromMinutes(30)).Corner);
        // Every place of the grid in both corners is used over two hours.
        Assert.Equal(2 * A.ShiftColumns * A.ShiftRows, seen.Count);
        // The drift stays small: well inside the safe area's margin, so the words never reach an edge.
        Assert.True(maxIn <= T.SafeArea.Horizontal && maxUp <= T.SafeArea.Vertical);
    }

    [Fact]
    public void The_text_changes_on_the_minute_with_the_clock()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), ArtModeLayout.NextTextChange(TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromSeconds(15), ArtModeLayout.NextTextChange(TimeSpan.FromSeconds(105)));
    }

    [Fact]
    public void It_is_cheap_a_few_frames_a_second_not_the_displays_rate()
    {
        // At the TV's 60 Hz: the pan's 10 steps a second, two 2 s fades a minute, the minute's text.
        double tv = ArtModeLayout.FramesPerMinute(60);
        Assert.InRange(tv, 600, 900);
        Assert.True(tv < 0.25 * 60 * 60, "under a quarter of the display's frames");
        // On the 240 Hz desk monitor it would still draw under an eighth of its frames.
        Assert.True(ArtModeLayout.FramesPerMinute(240) < 0.125 * 240 * 60);
        // Reduced motion: no pan, only the fades and the clock.
        Assert.True(ArtModeLayout.FramesPerMinute(60, pan: false) < 300);
    }

    [Fact]
    public void The_pictures_are_shuffled_by_the_day_and_kept_to_a_bound()
    {
        var all = Enumerable.Range(0, 100).ToList();
        var a = ArtModeLayout.Order(all, new DateOnly(2026, 11, 17));
        Assert.Equal(A.MaxSlides, a.Count);
        Assert.Equal(a.Count, a.Distinct().Count());
        Assert.Equal(a, ArtModeLayout.Order(all, new DateOnly(2026, 11, 17)));
        Assert.NotEqual(a, ArtModeLayout.Order(all, new DateOnly(2026, 11, 18)));
        Assert.Empty(ArtModeLayout.Order(new List<int>(), new DateOnly(2026, 11, 17)));
    }
}

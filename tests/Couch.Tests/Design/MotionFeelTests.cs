using Couch.Core.Design;
using Couch.Core.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

public class ScrollRuleTests
{
    [Fact]
    public void The_first_tiles_of_a_row_do_not_scroll()
    {
        Assert.Equal(0, ScrollRule.Target(viewport: 1920, extent: 5000, itemCentre: 300, anchor: 0.5));
    }

    [Fact]
    public void Further_along_the_focused_tile_sits_at_the_anchor()
    {
        double offset = ScrollRule.Target(1920, 5000, itemCentre: 2500, anchor: 0.5);
        Assert.Equal(2500 - 960, offset);
        Assert.Equal(960, 2500 - offset); // its centre is in the middle of the screen
    }

    [Fact]
    public void The_row_never_scrolls_past_its_end()
    {
        Assert.Equal(5000 - 1920, ScrollRule.Target(1920, 5000, itemCentre: 4900, anchor: 0.5));
    }

    [Fact]
    public void A_row_shorter_than_the_screen_never_scrolls()
    {
        Assert.Equal(0, ScrollRule.Target(1920, 1200, itemCentre: 1100, anchor: 0.5));
    }

    [Fact]
    public void Anchors_are_comfortable_places()
    {
        Assert.InRange(T.Motion.ScrollAnchorVertical, 0.3, 0.6);
    }

    [Fact]
    public void A_row_stops_on_a_tile_boundary_once_its_last_tile_is_in_view()
    {
        const double inset = T.SafeArea.Horizontal, pitch = T.Size.TileWideWidth + T.Size.TileGap;
        double viewport = T.ReferenceWidth, end = inset + 20 * pitch - T.Size.TileGap; // 20 tiles
        double Row(int i) => ScrollRule.Row(viewport, inset + i * pitch, inset, end, inset, pitch);
        // The first column while there is row to come...
        Assert.Equal(0, Row(0));
        Assert.Equal(5 * pitch, Row(5));
        // ...then the row stops: on a tile boundary, with the last tile whole in view.
        double stop = Row(19);
        Assert.Equal(stop, Row(17));
        Assert.Equal(0, stop % pitch, 6);
        Assert.True(end - stop <= viewport - inset + 0.5);
        Assert.True(viewport - inset - (end - stop) < pitch);
        // A short row never moves.
        Assert.Equal(0, ScrollRule.Row(viewport, inset + 2 * pitch, inset, inset + 3 * pitch - T.Size.TileGap, inset, pitch));
    }

    [Fact]
    public void A_row_keeps_the_focused_tile_in_the_first_column()
    {
        const double inset = T.SafeArea.Horizontal, pitch = T.Size.TileWideWidth + T.Size.TileGap;
        double extent = inset + 20 * pitch - T.Size.TileGap + inset, viewport = T.ReferenceWidth;
        // The first tile never moves; every later one lands where the first one is.
        Assert.Equal(0, ScrollRule.Leading(viewport, extent, itemStart: inset, inset));
        for (int i = 1; i < 14; i++)
            Assert.Equal(i * pitch, ScrollRule.Leading(viewport, extent, itemStart: inset + i * pitch, inset), 6);
        // Never past the end: the last tiles move right instead.
        Assert.Equal(extent - viewport, ScrollRule.Leading(viewport, extent, itemStart: inset + 19 * pitch, inset));
        // A short row never scrolls.
        Assert.Equal(0, ScrollRule.Leading(viewport, 1200, itemStart: inset + 2 * pitch, inset));
    }
}

public class ScrollFollowerTests
{
    private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1 / 60.0);

    private static List<double> Run(ScrollFollower f, TimeSpan time, TimeSpan? step = null)
    {
        var positions = new List<double>();
        var dt = step ?? Frame;
        for (var t = TimeSpan.Zero; t < time; t += dt) positions.Add(f.Step(dt));
        return positions;
    }

    [Fact]
    public void One_move_settles_within_the_scroll_token_without_overshooting()
    {
        var f = new ScrollFollower(0);
        f.SetTarget(500);
        var p = Run(f, T.Motion.Scroll.Duration);
        Assert.InRange(p[^1], 490, 500);
        Assert.All(p, x => Assert.InRange(x, 0, 500));
        for (int i = 1; i < p.Count; i++) Assert.True(p[i] >= p[i - 1], "never goes backwards");
        Run(f, TimeSpan.FromSeconds(1));
        Assert.True(f.Settled);
        Assert.Equal(500, f.Position);
    }

    [Fact]
    public void A_long_glide_ends_within_the_token_not_after_it()
    {
        // The review's case: a row moving one 16:9 tile and its gap (512 px), at 60 frames a second.
        var f = new ScrollFollower(0);
        f.SetTarget(512);
        Run(f, T.Motion.Scroll.Duration + Frame);
        Assert.True(f.Settled, $"still {512 - f.Position:0.00} px away at {T.Motion.Scroll.Milliseconds} ms");
    }

    [Fact]
    public void It_starts_quickly_and_eases_out()
    {
        var f = new ScrollFollower(0);
        f.SetTarget(500);
        var p = Run(f, T.Motion.Scroll.Duration);
        double firstThird = p[p.Count / 3], lastThird = p[^1] - p[2 * p.Count / 3];
        Assert.True(firstThird > 250, "most of the way in the first third");
        Assert.True(lastThird < 50, "only a little left in the last third");
    }

    [Fact]
    public void A_new_target_mid_glide_keeps_the_speed()
    {
        var f = new ScrollFollower(0);
        f.SetTarget(500);
        Run(f, TimeSpan.FromMilliseconds(110));
        double speed = f.Velocity;
        f.SetTarget(1000);
        Assert.Equal(speed, f.Velocity);
        double before = f.Position;
        f.Step(Frame);
        Assert.InRange(f.Position - before, speed * Frame.TotalSeconds * 0.8, speed * Frame.TotalSeconds * 3);
    }

    [Fact]
    public void A_slow_frame_lands_in_the_same_place_as_many_fast_ones()
    {
        var a = new ScrollFollower(0);
        var b = new ScrollFollower(0);
        a.SetTarget(800);
        b.SetTarget(800);
        Run(a, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(1));
        b.Step(TimeSpan.FromMilliseconds(200));
        Assert.Equal(a.Position, b.Position, 3);
    }

    [Fact]
    public void A_tiny_correction_jumps_instead_of_wobbling()
    {
        var f = new ScrollFollower(100);
        f.SetTarget(100.5);
        Assert.True(f.Settled);
        Assert.Equal(100.5, f.Position);
    }
}

public class StickTiltTests
{
    private static GamepadState Stick(double x, double y) =>
        new(true, GamepadButtons.None, (short)Math.Round(x * 32767), (short)Math.Round(y * 32767));

    [Fact]
    public void A_resting_or_worn_stick_does_not_tilt()
    {
        Assert.Equal(Tilt.None, StickTilt.Target(0, 0));
        Assert.Equal(Tilt.None, StickTilt.Target((short)(T.Focus.TiltDeadZone * 32767 * 0.9), 0));
        Assert.Equal(Tilt.None, StickTilt.Target(4000, -4000));
    }

    [Fact]
    public void Full_lean_is_reached_where_the_stick_starts_moving_focus()
    {
        var t = StickTilt.Target((short)(T.Focus.TiltFullAt * 32767), 0);
        Assert.Equal(1, t.X, 2);
        Assert.Equal(0, t.Y, 6);
        var past = StickTilt.Target(32767, 0);
        Assert.Equal(1, past.X, 6);
    }

    [Fact]
    public void The_lean_points_where_the_stick_points()
    {
        var t = StickTilt.Target(-12000, 9000);
        Assert.True(t.X < 0 && t.Y > 0);
        Assert.True(t.DegreesY < 0, "pushing left turns the left edge away");
        Assert.True(t.DegreesX < 0, "pushing up tips the top edge away");
        Assert.InRange(Math.Sqrt(t.X * t.X + t.Y * t.Y), 0, 1.0000001);
    }

    [Fact]
    public void The_lean_is_gentle()
    {
        Assert.InRange(T.Focus.MaxTiltDegrees, 1, 5);
        Assert.InRange(T.Focus.TiltShift, 2, 12);
        var full = new Tilt(1, 1);
        Assert.Equal(T.Focus.MaxTiltDegrees, Math.Abs(full.DegreesX));
    }

    [Fact]
    public void It_follows_the_stick_smoothly_and_settles_back_to_none()
    {
        var tilt = new StickTilt();
        var frame = TimeSpan.FromMilliseconds(16);
        double previous = 0;
        for (int i = 0; i < 10; i++)
        {
            double x = tilt.Update(Stick(0.45, 0), frame).X;
            Assert.True(x > previous, "eases towards the stick");
            previous = x;
        }
        for (int i = 0; i < 60; i++) tilt.Update(Stick(0.45, 0), frame);
        Assert.InRange(tilt.Current.X, 0.8, 1);
        for (int i = 0; i < 120; i++) tilt.Update(Stick(0, 0), frame);
        Assert.Equal(Tilt.None, tilt.Current);
    }

    [Fact]
    public void A_controller_that_goes_away_lets_the_tile_settle()
    {
        var tilt = new StickTilt();
        for (int i = 0; i < 30; i++) tilt.Update(Stick(0.45, 0.2), TimeSpan.FromMilliseconds(16));
        for (int i = 0; i < 120; i++) tilt.Update(GamepadState.None, TimeSpan.FromMilliseconds(16));
        Assert.True(tilt.Current.IsResting);
    }
}

public class NewMotionTokenTests
{
    [Fact]
    public void Artwork_cross_fades_slower_than_focus_so_fast_moves_do_not_flash()
    {
        Assert.True(T.Motion.ArtworkChange.Milliseconds > T.Motion.FocusMove.Milliseconds);
        Assert.Equal(T.Easing.EaseInOut, T.Motion.ArtworkChange.Easing);
    }

    [Fact]
    public void Scrolling_is_a_little_slower_than_the_focus_lift()
    {
        Assert.True(T.Motion.Scroll.Milliseconds > T.Motion.FocusMove.Milliseconds);
        Assert.True(T.Motion.Scroll.Milliseconds <= 400);
    }

    [Fact]
    public void Every_token_is_listed_once()
    {
        Assert.Equal(T.Motion.All.Count, T.Motion.All.Select(m => m.Name).Distinct().Count());
        Assert.Contains(T.Motion.ArtworkChange, T.Motion.All);
        Assert.Contains(T.Motion.Scroll, T.Motion.All);
    }
}

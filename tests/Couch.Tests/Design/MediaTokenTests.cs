using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

/// <summary>The tokens the films and shows screens added.</summary>
public class MediaTokenTests
{
    [Fact]
    public void Holds_are_long_enough_to_read_and_short_enough_to_get_out_of_the_way()
    {
        Assert.All(T.Motion.Holds, h => Assert.InRange(h.Hold.TotalSeconds, 2, 10));
        Assert.Equal(T.Motion.Holds.Count, T.Motion.Holds.Select(h => h.Name).Distinct().Count());
        // A seek only flashes the bar; a press shows the overlay for longer.
        Assert.True(T.Motion.PlayerSeekHold < T.Motion.PlayerOverlayHold);
    }

    [Fact]
    public void Media_sizes_are_on_the_grid_and_keep_their_shapes()
    {
        double[] sizes =
        [
            T.Size.ProgressHeight, T.Size.PosterWidth, T.Size.PosterHeight, T.Size.EpisodeThumbWidth, T.Size.EpisodeThumbHeight,
            T.Size.EpisodeRowHeight, T.Size.EpisodeRowMaxWidth, T.Size.BadgeSize, T.Size.UpNextWidth,
        ];
        Assert.All(sizes, s => Assert.Equal(0, s % 4));
        Assert.Equal(2.0 / 3.0, T.Size.PosterWidth / T.Size.PosterHeight, 3);
        Assert.Equal(16.0 / 9.0, T.Size.EpisodeThumbWidth / T.Size.EpisodeThumbHeight, 3);
        Assert.Equal(T.ReferenceWidth - 2 * T.SafeArea.Horizontal, T.Size.PlayerBarWidth);
    }

    [Fact]
    public void An_action_tile_is_tinted_but_stays_mostly_the_raised_surface() =>
        Assert.InRange(T.Material.ActionTileTint, 0.1, 0.5);

    [Fact]
    public void The_player_panel_keeps_room_for_the_transport_at_the_largest_text()
    {
        Assert.Equal(0, T.Size.PlayerPanelBottomReserve % 4);
        double transport = T.SafeArea.Vertical
            + (T.Type.Subtitle.LineHeight + T.Type.Caption.LineHeight) * T.Accessibility.LargerScale
            + T.Space.M + T.Size.PlayheadSize + T.Space.S;
        Assert.True(T.Size.PlayerPanelBottomReserve >= transport + T.Space.L);
        // Still room for the tab names and several lines.
        Assert.True(T.ReferenceHeight - T.SafeArea.Vertical - T.Size.PlayerPanelBottomReserve >= 6 * T.Size.RowHeight);
    }

    [Fact]
    public void An_episode_row_fits_inside_the_safe_area_even_when_lifted()
    {
        Assert.True(T.Size.EpisodeRowMaxWidth * T.Focus.WideScale <= T.ReferenceWidth - 2 * T.SafeArea.Horizontal);
        Assert.True(T.Size.EpisodeRowMaxWidth > T.Focus.WideFrom);
    }
}

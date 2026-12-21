using Couch.Core.Design;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

/// <summary>
/// The tvOS home rule (HeroRowsPlan): one whole row under the full shelf, the shelf shrinks on
/// Down past the first row and comes back on Up, the focused row is always whole on screen, and
/// no row is ever cut by the bottom edge (at most its title peeks, inside the safe area).
/// </summary>
public class HeroRowsPlanTests
{
    // A row as HeroRows lays it out: a Subtitle title, the gap for the lift, the tiles, the room for the shadow.
    private const double Title = 40; // T.Type.Subtitle.LineHeight
    private const double Wide = Title + T.Space.M + T.Size.TileWideHeight + T.Space.Xxl;
    private const double Poster = Title + T.Space.M + T.Size.TileHeight + T.Space.Xxl;

    [Fact]
    public void The_title_height_is_the_subtitle_line() => Assert.Equal(Title, T.Type.Subtitle.LineHeight);

    [Fact]
    public void On_the_shelf_one_whole_row_shows_under_it_and_nothing_peeks()
    {
        var plan = HeroRowsPlan.For(-1, [Wide, Wide, Wide], Title);
        Assert.False(plan.Compact);
        Assert.Equal(T.Size.TopShelfHeight, plan.HeroHeight);
        Assert.InRange(plan.HeroHeight / T.ReferenceHeight, 0.5, 0.6); // the hero takes a little over half
        Assert.Equal(0, plan.Offset);
        Assert.Equal([RowShow.Full, RowShow.Hidden, RowShow.Hidden], plan.Rows);
        var first = HeroRowsPlan.For(0, [Wide, Wide, Wide], Title); // the first row: the same
        Assert.Equal((plan.Compact, plan.HeroHeight, plan.Offset), (first.Compact, first.HeroHeight, first.Offset));
        Assert.Equal(plan.Rows, first.Rows);
    }

    [Fact]
    public void Down_past_the_first_row_shrinks_the_shelf_and_moves_up_one_row_per_press()
    {
        double[] rows = [Wide, Wide, Wide, Wide];
        var one = HeroRowsPlan.For(1, rows, Title);
        Assert.True(one.Compact);
        Assert.Equal(T.Size.TopShelfCompactHeight, one.HeroHeight);
        Assert.Equal(Wide, one.Offset);
        Assert.Equal([RowShow.Hidden, RowShow.Full, RowShow.Full, RowShow.Hidden], one.Rows); // two whole rows above the hint bar

        var two = HeroRowsPlan.For(2, rows, Title);
        Assert.Equal(2 * Wide, two.Offset);
        Assert.Equal([RowShow.Hidden, RowShow.Hidden, RowShow.Full, RowShow.Full], two.Rows);

        // Up again to the first row: the shelf is back at full size.
        Assert.False(HeroRowsPlan.For(0, rows, Title).Compact);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public void No_row_is_ever_cut_by_the_bottom_edge_and_the_focused_row_is_whole(int count)
    {
        foreach (var rows in new[] { Enumerable.Repeat(Wide, count).ToArray(), Enumerable.Range(0, count).Select(i => i % 2 == 0 ? Wide : Poster).ToArray(),
                     Enumerable.Repeat(Poster, count).ToArray() })
        {
            for (int focus = -1; focus < count; focus++)
            {
                var plan = HeroRowsPlan.For(focus, rows, Title);
                double viewport = plan.Viewport(T.ReferenceHeight), top = -plan.Offset;
                for (int i = 0; i < count; i++)
                {
                    double bottom = top + rows[i];
                    switch (plan.Rows[i])
                    {
                        case RowShow.Full:
                            // Whole, and its tiles end inside the safe area (only the room for the shadow may run past it).
                            Assert.True(top >= 0 && bottom - T.Space.Xxl <= viewport - T.Size.HintBarReserve + 0.5, $"row {i} shown whole but cut (focus {focus})");
                            break;
                        case RowShow.TitleOnly:
                            Assert.Fail($"row {i}'s title shows alone");
                            break;
                    }
                    top = bottom;
                }
                Assert.Equal(RowShow.Full, plan.Rows[Math.Max(0, focus)]);

            }
        }
    }

    [Fact]
    public void At_the_last_rows_the_rows_above_stay_in_view_instead_of_an_empty_screen()
    {
        double[] rows = [Wide, Wide, Wide, Wide];
        var last = HeroRowsPlan.For(3, rows, Title);
        // The last row ends above the hint bar's band, with the row before it in view above it.
        Assert.Equal([RowShow.Hidden, RowShow.Hidden, RowShow.Full, RowShow.Full], last.Rows);
        Assert.Equal(2 * Wide, last.Offset);
        // No more than 40 % of the rows' area is ever empty after moving down.
        for (int focus = 1; focus < rows.Length; focus++)
        {
            var plan = HeroRowsPlan.For(focus, rows, Title);
            double shown = plan.Rows.Select((r, i) => r == RowShow.Full ? rows[i] : 0).Sum();
            double area = plan.Viewport(T.ReferenceHeight) - T.Size.HintBarReserve;
            Assert.True(shown / area >= 0.6, $"focus {focus}: only {shown / area:0%} of the rows' area used");
        }
    }

    /// <summary>seen on a TV, 2026-12-15: Watch showed one row of posters at a time over a third of empty screen.</summary>
    [Fact]
    public void Two_whole_rows_of_shelf_covers_show_wherever_focus_is_down_in_them()
    {
        const double shelf = Title + T.Space.M + T.Size.TileShelfHeight + T.Space.Xxl;
        const double feature = Title + T.Space.M + T.Size.TileFeatureHeight + T.Space.Xxl;
        double[] rows = [feature, shelf, shelf, shelf, shelf];
        for (int focus = 1; focus < rows.Length; focus++)
        {
            var plan = HeroRowsPlan.For(focus, rows, Title);
            Assert.Equal(2, plan.Rows.Count(r => r == RowShow.Full));
            Assert.Equal(RowShow.Full, plan.Rows[focus]);
        }
    }

    [Fact]
    public void A_first_row_of_posters_makes_the_shelf_give_way_so_it_fits_whole()
    {
        var plan = HeroRowsPlan.For(-1, [Poster, Wide], Title);
        Assert.Equal(T.ReferenceHeight - T.Size.HintBarReserve - (Poster - T.Space.Xxl), plan.HeroHeight);
        Assert.Equal(RowShow.Full, plan.Rows[0]);
    }

    [Fact]
    public void Without_rows_the_shelf_is_full_size() =>
        Assert.Equal(T.Size.TopShelfHeight, HeroRowsPlan.For(-1, [], Title).HeroHeight);
}

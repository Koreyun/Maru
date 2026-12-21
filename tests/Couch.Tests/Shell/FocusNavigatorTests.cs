using Couch.Shell.Input;

namespace Couch.Tests.Shell;

public class FocusNavigatorTests
{
    // A 3 x 2 grid of 100 x 100 tiles with 20 px gaps:
    //   0 1 2
    //   3 4 5
    private static readonly FocusRect[] Grid =
    [
        new(0, 0, 100, 100), new(120, 0, 100, 100), new(240, 0, 100, 100),
        new(0, 120, 100, 100), new(120, 120, 100, 100), new(240, 120, 100, 100),
    ];

    [Theory]
    [InlineData(0, NavAction.Right, 1)]
    [InlineData(1, NavAction.Right, 2)]
    [InlineData(2, NavAction.Right, -1)] // no wrap-around
    [InlineData(1, NavAction.Left, 0)]
    [InlineData(0, NavAction.Left, -1)]
    [InlineData(1, NavAction.Down, 4)]
    [InlineData(4, NavAction.Up, 1)]
    [InlineData(5, NavAction.Down, -1)]
    [InlineData(3, NavAction.Up, 0)]
    public void Moves_in_a_grid_go_to_the_neighbour(int from, NavAction direction, int expected)
    {
        Assert.Equal(expected, FocusNavigator.Next(Grid[from], direction, Grid));
    }

    [Fact]
    public void A_box_in_the_same_row_beats_a_closer_one_off_to_the_side()
    {
        var from = new FocusRect(0, 0, 100, 100);
        FocusRect[] candidates =
        [
            new(110, 150, 100, 100), // close, but below the row
            new(400, 10, 100, 80),   // far, but in the row
        ];
        Assert.Equal(1, FocusNavigator.Next(from, NavAction.Right, candidates));
    }

    [Fact]
    public void Among_boxes_in_the_row_the_nearest_edge_wins_then_the_best_lined_up()
    {
        var from = new FocusRect(0, 100, 100, 100);
        FocusRect[] candidates =
        [
            new(300, 100, 100, 100),
            new(150, 160, 100, 100), // nearer, partly lined up
            new(150, 100, 100, 100), // equally near, exactly lined up
        ];
        Assert.Equal(2, FocusNavigator.Next(from, NavAction.Right, candidates));
    }

    [Fact]
    public void Going_down_from_a_wide_button_picks_the_tile_under_its_centre()
    {
        var wide = new FocusRect(0, 0, 340, 60);
        FocusRect[] row = [new(0, 100, 100, 100), new(120, 100, 100, 100), new(240, 100, 100, 100)];
        Assert.Equal(1, FocusNavigator.Next(wide, NavAction.Down, row));
    }

    [Fact]
    public void Out_of_the_beam_the_less_sideways_box_wins()
    {
        var from = new FocusRect(0, 0, 100, 100);
        FocusRect[] candidates = [new(200, 500, 100, 100), new(200, 150, 100, 100)];
        Assert.Equal(1, FocusNavigator.Next(from, NavAction.Right, candidates));
    }

    [Fact]
    public void A_box_behind_or_overlapping_the_current_one_is_not_a_target()
    {
        var from = new FocusRect(100, 100, 100, 100);
        FocusRect[] candidates = [new(50, 100, 100, 100), from];
        Assert.Equal(-1, FocusNavigator.Next(from, NavAction.Right, candidates));
    }

    [Fact]
    public void First_focus_goes_top_left()
    {
        FocusRect[] boxes = [new(240, 120, 10, 10), new(120, 0, 10, 10), new(0, 0, 10, 10), new(0, 120, 10, 10)];
        Assert.Equal(2, FocusNavigator.First(boxes));
        Assert.Equal(-1, FocusNavigator.First([]));
    }
}

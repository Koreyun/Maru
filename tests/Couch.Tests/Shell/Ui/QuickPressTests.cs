using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Pressing faster than the motion: with the glides and the shelf's height ON but their clock
/// slowed almost to a stop, every press lands mid-motion. Focus must go where it would go once
/// everything has settled (FocusController.LayoutBox reads the targets), never where a row happens
/// to be on its way: the owner's "Up landed on Details instead of Play".
/// </summary>
public class QuickPressTests
{
    private static GamesContext Games(int films = 0) => new()
    {
        Library = State(Enumerable.Range(1, 30)
            .Select(i => Steam(i.ToString("00"), "Game " + i.ToString("00"), lastPlayed: i <= 7 ? Now.AddDays(-i) : null))
            .ToArray()),
        Films = () => films > 0 ? new Couch.Tests.Shell.Games.HomeViewModelTests.FakeFilms(films, continuing: 3) : null,
    };

    /// <summary>
    /// Motion on, on a fixed clock: every frame is 16 ms of motion time times <paramref name="scale"/>,
    /// so a press (a few dozen frames) lands at the same point of the glide on every run.
    /// </summary>
    private static void MidMotion(Action test, double scale = 0.001)
    {
        bool animate = FocusScroller.Animate;
        double was = FocusScroller.TimeScale;
        FocusScroller.Animate = true;
        FocusScroller.TimeScale = scale;
        FocusScroller.FixedFrame = TimeSpan.FromMilliseconds(16);
        try { test(); }
        finally
        {
            FocusScroller.Animate = animate;
            FocusScroller.TimeScale = was;
            FocusScroller.FixedFrame = null;
        }
    }

    /// <summary>
    /// The owner's case, at several points of the glides: down two rows, along the row, up, down,
    /// up, up, up (each shelf has its buttons over it). Before the fix, one of these speeds landed on Details: the run's column was read
    /// from a tile still on its way to the first column.
    /// </summary>
    [Theory]
    [InlineData(0.002)]
    [InlineData(0.005)]
    [InlineData(0.01)]
    [InlineData(0.02)]
    [InlineData(0.04)]
    [InlineData(0.08)]
    public void Quick_presses_around_home_land_on_Play_at_any_point_of_a_glide(double scale) => Headless.Run(() => MidMotion(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new HomePage(Games()));
        ui.Press(NavAction.Down, NavAction.Down, NavAction.Right, NavAction.Right, NavAction.Up, NavAction.Down, NavAction.Up, NavAction.Up, NavAction.Up);
        Assert.Equal("Play", HintText.GetActivate((Control)ui.Focused!));
    }, scale));

    private static bool Gliding(ScrollViewer sv) => FocusScroller.TargetOffset(sv) != sv.Offset;

    [Fact]
    public void Up_up_from_the_second_row_while_the_shelves_come_back_lands_on_the_chips() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        // The Games space: each shelf glides to the first place.
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(Games()), ShellRoutes.Games);
        var layout = page.Layout;
        ui.Press(NavAction.Down);
        Assert.Equal(1, layout.FocusedRow);
        layout.RowsScroller.Offset = FocusScroller.TargetOffset(layout.RowsScroller);
        Headless.Settle();

        MidMotion(() =>
        {
            // Up, and Up again before anything has moved back: the first shelf is still scrolled
            // away above, but on its way.
            ui.Press(NavAction.Up);
            Assert.Equal(0, layout.FocusedRow);
            Assert.True(Gliding(layout.RowsScroller), "the shelves should still be gliding");
            ui.Press(NavAction.Up);
            Assert.IsType<Couch.Shell.Design.Controls.CouchChip>(ui.Focused);
        });
    });

    [Fact]
    public void Quick_presses_between_rows_go_one_row_at_a_time_and_back_to_the_tile_left() => Headless.Run(() => MidMotion(() =>
    {
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(Games(films: 8)));
        var layout = page.Layout;
        Assert.Equal(3, layout.RowBlocks.Count); // Continue, Recently added to Games, to Watch

        for (int row = 0; row < 3; row++)
        {
            ui.Press(NavAction.Down);
            Assert.Equal(row, layout.FocusedRow); // never a skipped row, never stuck
        }
        for (int row = 1; row >= 1; row--)
        {
            ui.Press(NavAction.Up, NavAction.Up); // over the shelf's own buttons
            Assert.Equal(row, layout.FocusedRow);
        }

        // Along row 1 while it glides, down, and straight back up: the tile we left.
        ui.Press(NavAction.Right, NavAction.Right);
        var left = ui.Focused;
        Assert.True(Gliding(ShellUi.RowOf((Visual)left!)!), "the row should still be gliding");
        ui.Press(NavAction.Down);
        Assert.Equal(2, layout.FocusedRow);
        ui.Press(NavAction.Up, NavAction.Up);
        Assert.Same(left, ui.Focused);
        ui.Press(NavAction.Right);
        Assert.NotSame(left, ui.Focused);
        Assert.Equal(1, layout.FocusedRow);
    }));
}

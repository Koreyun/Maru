using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Settings;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Directional focus on the real pages, laid out headless at 1920 x 1080 and at 4K (the TV's
/// Viewbox scale). These are the owner's "down on the stick did not move" cases: the home
/// page's shelf and rows, the games grid, the settings list, and a plain list with the focus lift.
/// </summary>
public class FocusEngineTests
{
    private static GamesContext Games(int count, int played = 7) => new()
    {
        Library = State(Enumerable.Range(1, count)
            .Select(i => Steam(i.ToString("00"), "Game " + i.ToString("00"), lastPlayed: i <= played ? Now.AddDays(-i) : null)).ToArray()),
    };

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(3840, 2160)]
    public void Home_down_goes_shelf_then_row_by_row_and_back_up_with_column_memory(double w, double h) => Headless.Run(() =>
    {
        using var ui = new ShellUi(w, h);
        ui.Show(new HomePage(Games(30)));
        var shelfButton = ui.Focused!;
        Assert.IsType<CouchButton>(shelfButton); // first focus: the shelf's Play

        Assert.True(ui.Press(NavAction.Down));
        var row1Tile = (Control)ui.Focused!;
        var row1 = ShellUi.RowOf(row1Tile);
        Assert.NotNull(row1);
        Assert.True(ui.Box(row1Tile).Top > ui.Box(shelfButton).Bottom);

        Assert.True(ui.Press(NavAction.Down));
        var row2Tile = (Control)ui.Focused!;
        var row2 = ShellUi.RowOf(row2Tile);
        Assert.NotSame(row1, row2);
        // The very next row, never skipping one: nothing focusable lies between them.
        var rows = ui.Frame.CurrentPage!.GetVisualDescendants().OfType<ScrollViewer>()
            .Where(s => s.VerticalScrollBarVisibility == Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled).ToList();
        Assert.Equal(rows.IndexOf(row1!) + 1, rows.IndexOf(row2!));

        // Along row 2, then up: back to the tile we left in row 1 (tvOS row memory)...
        ui.Press(NavAction.Right, NavAction.Right);
        var row2Third = ui.Focused;
        Assert.NotSame(row2Tile, row2Third);
        Assert.True(ui.Press(NavAction.Up)); // over the shelf's own buttons
        Assert.IsType<CouchButton>(ui.Focused);
        Assert.True(ui.Press(NavAction.Up));
        Assert.Same(row1Tile, ui.Focused);
        // ...and down again: back to where we were in row 2.
        Assert.True(ui.Press(NavAction.Down));
        Assert.Same(row2Third, ui.Focused);
        // Up to row 2's buttons, row 1, and row 1's Play.
        ui.Press(NavAction.Up, NavAction.Up, NavAction.Up);
        Assert.Equal("Play", HintText.GetActivate((Control)ui.Focused!));
    });

    [Fact]
    public void Home_edges_stop_with_a_bump_and_never_wrap() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new HomePage(Games(12)));
        var play = ui.Focused;
        Assert.False(ui.Press(NavAction.Up));
        Assert.Same(play, ui.Focused);
        Assert.Equal([NavAction.Up], ui.Bumps);
        Assert.Contains(Couch.Core.Design.UiSound.Bump, ui.Sounds.Played);

        ui.Press(NavAction.Down);
        var first = ui.Focused;
        Assert.False(ui.Press(NavAction.Left)); // the first tile of a row: no wrap, no jump up to the shelf
        Assert.Same(first, ui.Focused);
        // Holding right runs to the end of the row and stops there (into "All games" or the last tile).
        for (int i = 0; i < 40; i++) ui.Press(NavAction.Right);
        var end = ui.Focused;
        Assert.Same(ShellUi.RowOf((Visual)first!), ShellUi.RowOf((Visual)end!));
        Assert.False(ui.Press(NavAction.Right));
    });

    [Fact]
    public void Games_grid_moves_in_all_four_directions_and_the_partial_last_row_keeps_the_column() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new GameGridPage(Games(22, played: 0)), ShellRoutes.Games);
        var tiles = ui.Frame.CurrentPage!.GetVisualDescendants().OfType<CouchTile>().ToList();
        Assert.Equal(22, tiles.Count);
        var byRow = tiles.GroupBy(t => ui.Box(t).Top).OrderBy(g => g.Key).Select(g => g.OrderBy(t => ui.Box(t).Left).ToList()).ToList();
        int columns = byRow[0].Count;
        Assert.True(byRow.Count >= 3 && byRow[^1].Count < columns, "a partial last row");
        Assert.Same(byRow[0][0], ui.Focused);

        ui.Press(NavAction.Right);
        Assert.Same(byRow[0][1], ui.Focused);
        ui.Press(NavAction.Down);
        Assert.Same(byRow[1][1], ui.Focused);
        ui.Press(NavAction.Left);
        Assert.Same(byRow[1][0], ui.Focused);
        ui.Press(NavAction.Up);
        Assert.Same(byRow[0][0], ui.Focused);

        // The last column, down into the short last row: its last tile...
        foreach (var _ in Enumerable.Range(0, columns)) ui.Press(NavAction.Right);
        Assert.Same(byRow[0][^1], ui.Focused);
        Assert.False(ui.Press(NavAction.Right)); // edge: no wrap to the next row
        for (int r = 1; r < byRow.Count; r++) ui.Press(NavAction.Down);
        Assert.Same(byRow[^1][^1], ui.Focused);
        Assert.False(ui.Press(NavAction.Down));
        // ...and back up: the column we came from, not the short row's.
        ui.Press(NavAction.Up);
        Assert.Same(byRow[^2][^1], ui.Focused);
    });

    [Fact]
    public void Up_from_a_scrolled_grid_goes_to_the_row_above_not_to_the_header() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new GameGridPage(Games(40, played: 0)), ShellRoutes.Games);
        var tiles = ui.Frame.CurrentPage!.GetVisualDescendants().OfType<CouchTile>().ToList();
        var byRow = tiles.GroupBy(t => ui.Box(t).Top).OrderBy(g => g.Key).Select(g => g.OrderBy(t => ui.Box(t).Left).ToList()).ToList();
        ui.Press(NavAction.Right, NavAction.Down, NavAction.Down, NavAction.Down);
        Assert.Same(byRow[3][1], ui.Focused);
        // The grid has scrolled; row 0 is under the header now. Up walks the rows one by one.
        ui.Press(NavAction.Up);
        Assert.Same(byRow[2][1], ui.Focused);
        ui.Press(NavAction.Up);
        Assert.Same(byRow[1][1], ui.Focused);
        ui.Press(NavAction.Up);
        Assert.Same(byRow[0][1], ui.Focused);
        ui.Press(NavAction.Up);
        Assert.IsType<CouchChip>(ui.Focused); // then the header's sort and filter chips
    });

    [Fact]
    public void Page_down_moves_about_a_screen_in_a_long_grid() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new GameGridPage(Games(80, played: 0)), ShellRoutes.Games);
        var start = (Control)ui.Focused!;
        var grid = (Visual)start.GetVisualParent()!; // positions in the grid itself, whatever it has scrolled
        FocusRect In(Visual v) => FocusController.LayoutBox(v, grid)!.Value;
        Assert.True(ui.Press(NavAction.PageDown), "page down");
        double moved = In((Visual)ui.Focused!).Top - In(start).Top;
        Assert.True(moved >= 2 * Couch.Core.Design.DesignTokens.Floor.ShelfPitch, $"moved {moved}");
        Assert.Equal(In(start).Left, In((Visual)ui.Focused!).Left); // same column
        Assert.True(ui.Press(NavAction.PageUp), "page up");
        Assert.Same(start, ui.Focused);
        Assert.False(ui.Press(NavAction.PageUp)); // the top: a bump
    });

    [Fact]
    public void Settings_group_list_and_rows_go_across_and_back() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = new SettingsPage(new SettingsContext { Store = new MemorySettingsStore(TestPc.Settings), Capture = true });
        ui.Show(page, ShellRoutes.Settings);
        Assert.Same(page.GroupRow(SettingGroup.PictureAndTv), ui.Focused);
        ui.Press(NavAction.Down);
        Assert.Same(page.GroupRow(SettingGroup.Sound), ui.Focused);
        Assert.True(ui.Press(NavAction.Right));
        var row = ui.Focused!;
        Assert.NotSame(page.GroupRow(SettingGroup.Sound), row);
        ui.Press(NavAction.Down, NavAction.Down);
        Assert.NotSame(row, ui.Focused);
        Assert.NotSame(page.GroupRow(SettingGroup.Sound), ui.Focused);
        // Left from any row returns to the group it belongs to.
        Assert.True(ui.Press(NavAction.Left));
        Assert.Same(page.GroupRow(SettingGroup.Sound), ui.Focused);
    });

    [Fact]
    public void The_focus_lift_never_makes_the_rows_below_look_to_the_right() => Headless.Run(() =>
    {
        // The bug's shape: a vertical list where the focused row is scaled up about its centre.
        // Measured with the transform, every other row seemed "to the right" (Right walked down
        // the list) and the focused box overlapped the next one.
        var list = new StackPanel { Spacing = 12, Width = 880 };
        for (int i = 0; i < 4; i++) list.Children.Add(new CouchListRow { Title = "Row " + i });
        var page = new Border { Child = list };
        using var ui = new ShellUi();
        ui.Show(page, "list");
        Assert.Same(list.Children[0], ui.Focused);
        Headless.Settle(); // the lift has finished growing
        Assert.False(ui.Press(NavAction.Right));
        Assert.Same(list.Children[0], ui.Focused);
        Assert.True(ui.Press(NavAction.Down));
        Assert.Same(list.Children[1], ui.Focused);
        Assert.True(ui.Press(NavAction.Down));
        Assert.Same(list.Children[2], ui.Focused);
    });

    [Fact]
    public void Nothing_is_left_unfocused_after_a_press() => Headless.Run(() =>
    {
        var first = new Button { Content = "first" };
        var second = new Button { Content = "second" };
        var page = new StackPanel { Spacing = 12, Children = { first, second } };
        using var ui = new ShellUi();
        ui.Show(page, "list");
        Assert.Same(first, ui.Focused);
        page.Children.Remove(first); // the focused control goes (a page rebuilt itself)
        Headless.Settle();
        Assert.Null(ui.Focused);
        ui.Press(NavAction.ScrollDown); // any press, even one with nothing to do here
        Assert.Same(second, ui.Focused);
    });

    [Fact]
    public void Focus_never_lands_on_a_hidden_or_disabled_control() => Headless.Run(() =>
    {
        var hidden = new Button { Content = "hidden", IsVisible = false };
        var off = new Button { Content = "off", IsEnabled = false };
        var top = new Button { Content = "top" };
        var bottom = new Button { Content = "bottom" };
        var page = new StackPanel { Spacing = 12, Children = { top, hidden, off, bottom } };
        using var ui = new ShellUi();
        ui.Show(page, "list");
        Assert.Same(top, ui.Focused);
        ui.Press(NavAction.Down);
        Assert.Same(bottom, ui.Focused);
    });
}

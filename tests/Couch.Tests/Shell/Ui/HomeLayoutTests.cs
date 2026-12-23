using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using static Couch.Tests.Shell.Games.GamesTestData;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The pages of covers on floors (the Games space, Home) laid out headless at 1920 x 1080: every
/// cover the same size at rest, rows starting on the safe margin with the focused cover kept there,
/// each shelf taking its place on Down and Up, and no shown cover ever cut by the screen. Motion is switched off (FocusScroller.Animate),
/// so what is checked is where things land, never how fast they get there.
/// </summary>
public class HomeLayoutTests
{
    private static GamesContext Games() => new()
    {
        Library = State(Enumerable.Range(1, 30)
            .Select(i => Steam(i.ToString("00"), "Game " + i.ToString("00"), lastPlayed: i <= 7 ? Now.AddDays(-i) : null, favourite: i % 6 == 0))
            .ToArray()),
    };

    private static void Still(Action test)
    {
        bool was = FocusScroller.Animate;
        FocusScroller.Animate = false;
        try { test(); }
        finally { FocusScroller.Animate = was; }
    }

    /// <summary>A control's box on the screen (no lift, no tilt): scrollers arrange their content at minus the offset, so layout already has it.</summary>
    private static Rect OnScreen(Visual v, Visual page)
    {
        var box = FocusController.LayoutBox(v, page)!.Value;
        return new Rect(box.X, box.Y, box.Width, box.Height);
    }

    [Fact]
    public void Every_cover_in_every_row_is_the_same_size_and_rows_start_on_the_safe_margin() => Headless.Run(() => Still(() =>
    {
        using var ui = new ShellUi();
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(Games()), ShellRoutes.Games);
        Assert.Equal(5, page.Layout.RowBlocks.Count); // Continue playing, Recently added, Favourites, Not played yet, Installed: no strip of entry tiles
        foreach (var block in page.Layout.RowBlocks)
        {
            var tiles = block.GetVisualDescendants().OfType<CouchTile>().ToList();
            Assert.NotEmpty(tiles);
            Assert.All(tiles, t => Assert.Equal(new Size(T.Floor.Shelf.Width, T.Floor.Shelf.Height), t.Bounds.Size));
            Assert.Equal(T.SafeArea.Horizontal, OnScreen(tiles[0], page).X, 3);
            // The art fills the cover, cropped: never resized per picture.
            Assert.All(tiles, t => Assert.Contains(t.GetVisualDescendants().OfType<Image>(), i => i.Stretch == Avalonia.Media.Stretch.UniformToFill));
        }
    }));

    [Fact]
    public void Moving_along_a_row_keeps_the_first_column_then_stops_with_the_last_tile_in_view() => Headless.Run(() => Still(() =>
    {
        using var ui = new ShellUi();
        var page = ui.Show(new GamesSpacePage(Games()), ShellRoutes.Games);
        ui.Press(NavAction.Down); // the Recently added row (20 covers and See all)
        var row = ShellUi.RowOf((Visual)ui.Focused!)!;
        var tiles = row.GetVisualDescendants().OfType<CouchTile>().ToList();
        double peekEnd = T.SafeArea.Horizontal - T.Floor.Gap; // what peeks before the first column is faded away
        bool stopped = false;
        for (int i = 0; i < tiles.Count + 3; i++)
        {
            ui.Press(NavAction.Right);
            var focused = OnScreen((Visual)ui.Focused!, page);
            // tvOS: the focused tile keeps the first column until the row's end is in view; then
            // the row stops and focus moves across the tiles in view.
            if (!stopped && focused.X > T.SafeArea.Horizontal + 0.5) stopped = true;
            if (!stopped) Assert.Equal(T.SafeArea.Horizontal, focused.X, 3);
            Assert.True(focused.Right <= T.ReferenceWidth - T.SafeArea.Horizontal + 0.5, "the focused tile is whole");
            // Never a cut tile at the left: every tile in view starts at the first column or later
            // (or only peeks inside the faded edge).
            foreach (var t in tiles.Select(t => OnScreen(t, page)).Where(b => b.Right > 0 && b.X < T.ReferenceWidth))
                Assert.True(t.X >= T.SafeArea.Horizontal - 0.5 || t.Right <= peekEnd + 0.5, $"a cut tile at {t}");
        }
        Assert.True(stopped, "the row stops before its end");
        var last = OnScreen(tiles[^1], page);
        Assert.True(last.Right <= T.ReferenceWidth - T.SafeArea.Horizontal + 0.5, "the last tile is in view");
        Assert.True(T.ReferenceWidth - T.SafeArea.Horizontal - last.Right < T.Floor.Shelf.Pitch + T.Floor.Shelf.StepAside, "less than one tile of room after it");
    }));

    [Fact]
    public void Down_and_up_bring_each_shelf_to_the_first_place_whole_under_the_fixed_header() => Headless.Run(() => Still(() =>
    {
        using var ui = new ShellUi();
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(Games()), ShellRoutes.Games);
        var layout = page.Layout;
        double chipsFoot = page.Chips.Max(c => OnScreen(c, page).Bottom);

        void Check(int row)
        {
            Assert.Equal(row, layout.FocusedRow);
            var tile = OnScreen((Visual)ui.Focused!, page);
            // Standing on the first floor, whole even when risen, clear of the chips and the hint bar.
            Assert.Equal(T.Floor.GamesLineY, tile.Bottom, 1);
            Assert.True(T.Floor.GamesLineY - T.Floor.Shelf.FocusHeight >= chipsFoot, "the risen cover is under the chips");
            Assert.True(tile.Bottom <= T.ReferenceHeight - T.Size.HintBarReserve);
            // The next shelf stands whole below it.
            if (row + 1 < layout.RowBlocks.Count)
                Assert.Equal(T.Floor.GamesLineY + T.Floor.ShelfPitch, OnScreen(layout.RowBlocks[row + 1].Covers[0], page).Bottom, 1);
        }

        Assert.IsType<CouchTile>(ui.Focused, exactMatch: false); // the page starts on the game played last
        Assert.Equal("steam:01", ((Control)ui.Focused!).Tag);
        Check(0);
        for (int row = 1; row < layout.RowBlocks.Count; row++) { ui.Press(NavAction.Down); Check(row); }
        for (int row = layout.RowBlocks.Count - 2; row >= 0; row--) { ui.Press(NavAction.Up); Check(row); }
        ui.Press(NavAction.Up);
        Assert.IsType<CouchChip>(ui.Focused); // the view chips over the first shelf
        ui.Press(NavAction.Down);
        Check(0);
    }));

    [Fact]
    public void Only_the_shelf_with_focus_is_lit_and_names_its_risen_cover() => Headless.Run(() => Still(() =>
    {
        using var ui = new ShellUi();
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(Games()), ShellRoutes.Games);
        for (int row = 0; row < 3; row++)
        {
            var shelf = page.Layout.RowBlocks[row];
            Assert.True(shelf.Lit);
            Assert.Same(ui.Focused, shelf.CurrentCover);
            Assert.Equal(((CouchTile)ui.Focused!).Title, shelf.ShownName);
            Assert.All(page.Layout.RowBlocks.Where(b => b != shelf), b => { Assert.False(b.Lit); Assert.Equal("", b.ShownName); });
            ui.Press(NavAction.Down);
        }
    }));

    [Fact]
    public void The_name_under_the_last_cover_is_never_cut_by_the_screen() => Headless.Run(() => Still(() =>
    {
        using var ui = new ShellUi();
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(Games()), ShellRoutes.Games);
        ui.Press(NavAction.Down);
        var shelf = page.Layout.RowBlocks[1];
        for (int i = 0; i < shelf.Covers.Count; i++)
        {
            var name = shelf.NameBox;
            Assert.True(name.Width > 0 && name.X >= T.SafeArea.Horizontal - 0.5 && name.Right <= T.ReferenceWidth - T.SafeArea.Horizontal + 0.5, $"the name of cover {i} at {name}");
            ui.Press(NavAction.Right);
        }
    }));

    [Fact]
    public void Every_tile_in_the_games_grid_is_the_same_poster_size() => Headless.Run(() => Still(() =>
    {
        using var ui = new ShellUi();
        var page = ui.Show(new GameGridPage(Games()), ShellRoutes.GameGrid);
        var tiles = page.GetVisualDescendants().OfType<CouchTile>().ToList();
        Assert.Equal(30, tiles.Count);
        Assert.All(tiles, t => Assert.Equal(new Size(T.Floor.Grid.Width, T.Floor.Grid.Height), t.Bounds.Size));
        Assert.Equal(T.SafeArea.Horizontal, OnScreen(tiles[0], page).X, 3);
    }));

    [Fact]
    public void Home_has_three_shelves_of_one_cover_size_one_on_the_floor_at_a_time() => Headless.Run(() => Still(() =>
    {
        var films = new Couch.Tests.Shell.Games.HomeViewModelTests.FakeFilms(8, continuing: 3);
        var ctx = new GamesContext { Library = Games().Library, Films = () => films };
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        var layout = page.Layout;
        Assert.Equal(3, layout.RowBlocks.Count); // Continue (games, films and episodes), Recently added to Games, to Watch
        foreach (var block in layout.RowBlocks)
            Assert.All(block.GetVisualDescendants().OfType<CouchTile>(), t => Assert.Equal(new Size(T.Floor.Home.Width, T.Floor.Home.Height), t.Bounds.Size));

        void NothingCut(int? shown = null)
        {
            // The shown shelf stands on Home's one floor, whole; the others are out of the band.
            Assert.Equal(shown ?? Math.Max(0, layout.FocusedRow), layout.ShownRow);
            var band = OnScreen(layout.RowsScroller, page);
            for (int i = 0; i < layout.RowBlocks.Count; i++)
            {
                var box = OnScreen(layout.RowBlocks[i].Covers[0], page);
                if (i == layout.ShownRow) Assert.Equal(T.Floor.HomeLineY, box.Bottom, 1);
                else Assert.True(box.Bottom <= band.Top || box.Top >= T.ReferenceHeight, $"shelf {i} shows ({box}) with focus on {layout.FocusedRow}");
            }
        }
        NothingCut();
        for (int row = 0; row < 3; row++)
        {
            ui.Press(NavAction.Down);
            Assert.Equal(row, layout.FocusedRow);
            NothingCut();
        }
        Assert.Equal("film:1", page.Layout.RowBlocks[2].GetVisualDescendants().OfType<CouchTile>().First().Tag);
        // Every space's row ends with See all, into its space; Continue holds both spaces and has none.
        foreach (var block in layout.RowBlocks.Skip(1))
            Assert.Equal("See all", block.GetVisualDescendants().OfType<CouchTile>().Last().Title);
        Assert.DoesNotContain(layout.RowBlocks[0].GetVisualDescendants().OfType<CouchTile>(), t => t.Title == "See all");
        for (int row = 1; row >= 0; row--)
        {
            ui.Press(NavAction.Up); // the buttons, over the same shelf
            Assert.Equal(-1, layout.FocusedRow);
            NothingCut(row + 1);
            ui.Press(NavAction.Up);
            Assert.Equal(row, layout.FocusedRow);
            NothingCut();
        }

        // Continue, most recent first: Game 01 (a day ago), then the three shows, then the other games.
        var tags = layout.RowBlocks[0].GetVisualDescendants().OfType<CouchTile>().Select(t => t.Tag).ToList();
        Assert.Equal(["steam:01", "episode:101", "episode:102", "episode:103", "steam:02"], tags.Take(5));
        Assert.Equal(10, tags.Count); // HomeViewModel.RowLimit
        // A on an episode plays on; See all (Recently added to Watch) opens the Watch space.
        Assert.Equal(0, layout.FocusedRow);
        ui.Press(NavAction.Right);
        Assert.Equal("Play", HintText.GetActivate((Control)ui.Focused!));
        ui.Press(NavAction.Activate);
        Assert.Equal(["episode:101"], films.Opened);
        ui.Press(NavAction.Down, NavAction.Down);
        Assert.Equal(2, layout.FocusedRow);
        for (int i = 0; i < 12; i++) ui.Press(NavAction.Right);
        Assert.Equal("See all", ((CouchTile)ui.Focused!).Title);
        ui.Press(NavAction.Activate);
        Assert.Equal(1, films.SpaceOpened);
    }));
}

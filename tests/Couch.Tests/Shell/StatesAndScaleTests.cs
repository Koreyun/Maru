using Couch.Core.Design;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Media;
using Couch.Tests.Shell.Media;
using static Couch.Tests.Shell.Games.GamesTestData;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell;

/// <summary>
/// Every screen's empty, busy and stopped states (one notice, one action at most), and a library
/// of 2,000 games: the grid keeps every game, home rows stay short, and focus and scrolling stay
/// correct from the first tile to the last.
/// </summary>
public sealed class StatesAndScaleTests : IDisposable
{
    private readonly MediaWorld _media = new();

    public void Dispose() => _media.Dispose();

    // ---- empty states ----

    [Fact]
    public void Games_grid_with_no_games_offers_a_refresh()
    {
        var vm = new GameGridViewModel(State(_ => ScanOf()));
        var empty = vm.Empty!;
        Assert.Equal("No games found", empty.Title);
        Assert.Equal(EmptyAction.RefreshLibrary, empty.Action);
        Assert.Equal("Refresh library", empty.ActionLabel);
        Assert.Equal(NoticeKind.Info, empty.Kind);
    }

    [Fact]
    public void Games_grid_without_a_scanner_has_no_button_that_would_do_nothing()
    {
        Assert.Equal(EmptyAction.None, new GameGridViewModel(State()).Empty!.Action);
    }

    [Fact]
    public void Games_grid_says_when_there_are_no_favourites()
    {
        var vm = new GameGridViewModel(State(Steam("1", "Ember"))) { FavouritesOnly = true };
        Assert.Equal("No favourites yet", vm.Empty!.Title);
        Assert.Null(vm.Empty!.ActionLabel);
        vm.FavouritesOnly = false;
        Assert.Null(vm.Empty);
    }

    [Fact]
    public async Task Games_grid_shows_placeholders_not_a_spinner_while_the_first_scan_runs()
    {
        var gate = new ManualResetEventSlim();
        var state = State(_ => { gate.Wait(); return ScanOf(Steam("1", "Ember")); });
        var refresh = state.RefreshAsync();
        var vm = new GameGridViewModel(state);
        Assert.True(vm.FirstScan);
        Assert.Null(vm.Empty); // no busy notice: placeholder covers hold the grid's place
        gate.Set();
        await refresh;
        Assert.False(new GameGridViewModel(state).FirstScan);
    }

    [Fact]
    public async Task Games_grid_after_a_failed_first_scan_says_so_with_try_again()
    {
        var state = State(_ => throw new IOException("drive not ready"));
        await state.RefreshAsync();
        var empty = new GameGridViewModel(state).Empty!;
        Assert.Equal(NoticeKind.Error, empty.Kind);
        Assert.Equal("Your games could not be read", empty.Title);
        Assert.Equal(EmptyAction.TryAgain, empty.Action);
        Assert.Equal("Try again", empty.ActionLabel);
    }

    [Fact]
    public void A_filter_with_no_results_offers_every_game_again()
    {
        var vm = new GameGridViewModel(State(Steam("1", "Ember"))) { Genre = "Racing" };
        Assert.Equal("No games match", vm.Empty!.Title);
        // The card says it once: the sentence under the title is what to do (overnight UI polish, 2026-12-09).
        Assert.DoesNotContain("match", vm.Empty!.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(EmptyAction.ShowAll, vm.Empty!.Action);
        Assert.Equal("Show all games", vm.Empty!.ActionLabel);
    }

    [Fact]
    public void Media_home_states_each_say_what_to_do()
    {
        var home = new MediaHomeViewModel(_media.Library, Couch.Media.Playback.PlaybackRules.Default);
        home.Load(hasFolders: false, scanning: false);
        Assert.Equal(EmptyAction.OpenSettings, home.Empty!.Action);
        Assert.Equal("Open settings", home.Empty!.ActionLabel);
        home.Load(hasFolders: true, scanning: true);
        Assert.Equal(NoticeKind.Busy, home.Empty!.Kind);
        home.Load(hasFolders: true, scanning: false);
        Assert.Equal("No films or shows found", home.Empty!.Title);

        _media.Add(@"Films\Heat (1995)\Heat (1995).mkv");
        home.Load(hasFolders: true, scanning: false);
        Assert.Null(home.Empty);
    }

    [Fact]
    public void Media_grids_count_and_go_back_when_empty()
    {
        var films = new MediaGridViewModel(_media.Library, MediaGridKind.Films);
        films.Load();
        Assert.Equal("No films yet", films.Empty.Title);
        Assert.Equal(EmptyAction.Back, films.Empty.Action);
        _media.Add(@"Films\Heat (1995)\Heat (1995).mkv");
        films.Load();
        Assert.Equal("1 film", films.CountText);
    }

    [Fact]
    public void A_missing_film_or_show_is_an_error_with_back()
    {
        foreach (var missing in new[] { FilmDetailsViewModel.Missing, ShowViewModel.Missing })
        {
            Assert.Equal(NoticeKind.Error, missing.Kind);
            Assert.Equal(EmptyAction.Back, missing.Action);
            Assert.DoesNotContain("Press B", missing.Text); // the button says it; no instructions in prose
        }
    }

    [Fact]
    public void Home_without_games_says_so_on_the_shelf()
    {
        var vm = new HomeViewModel(State());
        Assert.Empty(vm.Rows);
        Assert.Equal("No games yet", vm.Shelf.Title);
    }

    // ---- 2,000 games ----

    private static Game[] ManyGames(int count) =>
        [.. Enumerable.Range(0, count).Select(i => Steam(i.ToString(), $"Game {i:0000}", lastPlayed: i < 15 ? Now.AddHours(-i) : null, favourite: i % 50 == 0))];

    [Fact]
    public void A_big_library_keeps_every_game_in_the_grid_and_counts_them_readably()
    {
        var vm = new GameGridViewModel(State(ManyGames(2000)));
        Assert.Equal(2000, vm.Items.Count);
        Assert.Equal("2,000 games", vm.CountText);
        Assert.Equal("Game 0000", vm.Items[0].Name);
        Assert.Equal("Game 1999", vm.Items[^1].Name);
        Assert.Null(vm.Empty);
    }

    [Fact]
    public void A_big_library_keeps_home_rows_short_and_the_games_space_ends_them_with_see_all()
    {
        var rows = new HomeViewModel(State(ManyGames(2000))).Rows;
        Assert.All(rows, r => Assert.True(r.Games.Count <= HomeViewModel.RowLimit));
        var recent = rows.Single(r => r.Title == HomeViewModel.NewInGames);
        Assert.True(recent.More);
        Assert.Equal(HomeViewModel.RowLimit, recent.Games.Count);
        // The space holds the rest: every row at most RowLimit, a cut row knows its full count.
        var space = Couch.Library.Games.GameBrowse.SpaceRows(State(ManyGames(2000)).Games, []);
        Assert.All(space, r => Assert.True(r.Games.Count <= Couch.Library.Games.GameBrowse.RowLimit));
        Assert.Contains(space, r => r.More && r.Total == 2000);
    }

    /// <summary>The games grid's boxes as the page lays them out: cover tiles in rows across the safe width.</summary>
    private static (List<FocusRect> Boxes, int Columns) GridBoxes(int count)
    {
        double width = T.ReferenceWidth - 2 * T.SafeArea.Horizontal;
        int columns = (int)((width + T.Size.TileGap) / (T.Size.GridTileWidth + T.Size.TileGap));
        var boxes = new List<FocusRect>(count);
        for (int i = 0; i < count; i++)
        {
            int row = i / columns, col = i % columns;
            boxes.Add(new FocusRect(T.SafeArea.Horizontal + col * (T.Size.GridTileWidth + T.Size.TileGap),
                T.Space.Xl + row * (T.Size.GridTileHeight + T.Size.TileRowGap), T.Size.GridTileWidth, T.Size.GridTileHeight));
        }
        return (boxes, columns);
    }

    [Fact]
    public void Focus_moves_correctly_across_a_grid_of_2000_games()
    {
        var (boxes, columns) = GridBoxes(2000);
        Assert.Equal(T.Size.GridColumns, columns);
        Assert.Equal(0, FocusNavigator.First(boxes));
        // As the host moves inside the grid's scroller: no diagonal escape out of a row.
        int Grid(int i, NavAction d) => FocusNavigator.Next(boxes[i], d, boxes, null, sideways: true, inGrid: true);
        for (int i = 0; i < boxes.Count; i++)
        {
            int col = i % columns;
            Assert.Equal(col == columns - 1 || i == boxes.Count - 1 ? -1 : i + 1, Grid(i, NavAction.Right));
            Assert.Equal(col == 0 ? -1 : i - 1, Grid(i, NavAction.Left));
            // Down: the tile below, or (above a partial last row) the last tile; nothing from the last row.
            int below = i + columns < boxes.Count ? i + columns : i / columns < (boxes.Count - 1) / columns ? boxes.Count - 1 : -1;
            Assert.Equal(below, Grid(i, NavAction.Down));
            Assert.Equal(i - columns >= 0 ? i - columns : -1, Grid(i, NavAction.Up));
        }
    }

    [Fact]
    public void Scrolling_keeps_every_focused_game_on_screen_in_a_grid_of_2000()
    {
        var (boxes, _) = GridBoxes(2000);
        // The grid's scroller: the screen below the header (title, count and options).
        double viewport = T.ReferenceHeight - (T.SafeArea.Vertical + T.Type.Title.LineHeight + T.Type.Body.LineHeight + T.Space.L + T.Size.ButtonHeight);
        double extent = boxes[^1].Bottom + T.SafeArea.Vertical;
        double previous = 0;
        for (int i = 0; i < boxes.Count; i++)
        {
            var b = boxes[i];
            double offset = ScrollRule.Target(viewport, extent, b.CenterY, T.Motion.ScrollAnchorVertical);
            Assert.InRange(offset, 0, extent - viewport);
            Assert.True(b.Top - offset >= 0 && b.Bottom - offset <= viewport, $"tile {i} is not fully on screen");
            Assert.True(offset >= previous, "moving on never scrolls back");
            previous = offset;
        }
    }

    [Fact]
    public void The_spinner_turns_like_the_loading_screen()
    {
        Assert.Equal(T.Motion.SpinnerDegreesPerSecond, LoadingLook.SpinnerDegreesPerSecond);
        Assert.Equal(T.Size.IconSize * 2, T.Size.SpinnerSize); // the notice icon's place
    }
}

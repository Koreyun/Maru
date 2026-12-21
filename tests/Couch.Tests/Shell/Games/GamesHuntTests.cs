using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Tests.Fakes;
using Couch.Tests.Shell.Ui;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Games;

/// <summary>
/// The bug hunt of 2026-12-17 on the Games pages and Home: focus stays where it is when the library
/// changes under it, and what Steam does shows on a page that was away or built before Steam was read.
/// </summary>
public sealed class GamesHuntTests
{
    private static Game[] Library() =>
        [.. Enumerable.Range(1, 8).Select(i => Steam(i.ToString("00"), "Game " + i.ToString("00"), lastPlayed: i <= 4 ? Now.AddDays(-i) : null))];

    private static void Still(Action test)
    {
        bool was = FocusScroller.Animate;
        FocusScroller.Animate = false;
        try { test(); }
        finally { FocusScroller.Animate = was; }
    }

    private static string? RowTitle(InputElement? focused) => (focused as Control)?.GetVisualAncestors().OfType<FloorShelf>().FirstOrDefault()?.Title;

    private static Control Cover(IReadOnlyList<FloorShelf> rows, string row, string tag) =>
        rows.Single(r => r.Title == row).Covers.Single(c => Equals(c.Tag, tag));

    [Fact]
    public void A_game_in_several_shelves_keeps_focus_in_the_shelf_it_was_in() => Headless.Run(() => Still(() =>
    {
        var ctx = new GamesContext { Library = State(Library()) };
        using var ui = new ShellUi();
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(ctx), ShellRoutes.Games);
        Cover(page.Layout.RowBlocks, "Installed", "steam:02").Focus(NavigationMethod.Directional);
        Headless.Settle();

        ctx.Library.SetFavourite("steam:02", true); // X, Add to favourites: the Favourites shelf arrives above
        Headless.Settle();

        Assert.Contains("Favourites", page.RowTitles);
        Assert.Equal("steam:02", (ui.Focused as Control)?.Tag);
        Assert.Equal("Installed", RowTitle(ui.Focused));
    }));

    [Fact]
    public void A_game_that_leaves_its_shelf_hands_focus_to_the_next_one_there() => Headless.Run(() => Still(() =>
    {
        var games = Library().Select((g, i) => g with { Favourite = i is 0 or 1 or 2 }).ToArray();
        var ctx = new GamesContext { Library = State(games) };
        using var ui = new ShellUi();
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(ctx), ShellRoutes.Games);
        Cover(page.Layout.RowBlocks, "Favourites", "steam:02").Focus(NavigationMethod.Directional);
        Headless.Settle();

        ctx.Library.SetFavourite("steam:02", false);
        Headless.Settle();

        Assert.Equal("Favourites", RowTitle(ui.Focused));
        Assert.Equal("steam:03", (ui.Focused as Control)?.Tag);
    }));

    [Fact]
    public void A_view_chip_keeps_focus_when_the_library_changes() => Headless.Run(() => Still(() =>
    {
        var ctx = new GamesContext { Library = State(Library()) };
        using var ui = new ShellUi();
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(ctx), ShellRoutes.Games);
        ui.Press(NavAction.Up);
        page.Chips.Last().Focus(NavigationMethod.Directional);
        Headless.Settle();
        Assert.Equal("Not started", ((CouchChip)ui.Focused!).Content);

        ctx.Library.SetFavourite("steam:05", true); // the Favourites chip comes in before it
        Headless.Settle();

        Assert.Equal("Not started", (ui.Focused as CouchChip)?.Content);
    }));

    [Fact]
    public void See_all_keeps_focus_when_the_library_changes() => Headless.Run(() => Still(() =>
    {
        var ctx = new GamesContext { Library = State(Library()) };
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        var row = page.Layout.RowBlocks.Single(r => r.Title == HomeViewModel.NewInGames);
        row.Covers[^1].Focus(NavigationMethod.Directional);
        Headless.Settle();
        Assert.Equal("See all", ((CouchTile)ui.Focused!).Title);

        ctx.Library.SetFavourite("steam:05", true);
        Headless.Settle();

        Assert.Equal("See all", (ui.Focused as CouchTile)?.Title);
        Assert.Equal(HomeViewModel.NewInGames, RowTitle(ui.Focused));
    }));

    [Fact]
    public void On_Home_a_game_in_Continue_and_Recently_added_keeps_focus_where_it_was() => Headless.Run(() => Still(() =>
    {
        var ctx = new GamesContext { Library = State(Library()) };
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        foreach (string id in new[] { "steam:01", "steam:03" }) // the first of Continue has a rule of its own
        {
            Cover(page.Layout.RowBlocks, HomeViewModel.NewInGames, id).Focus(NavigationMethod.Directional);
            Headless.Settle();
            ctx.Library.SetFavourite(id, true);
            Headless.Settle();
            Assert.Equal(id, (ui.Focused as Control)?.Tag);
            Assert.Equal(HomeViewModel.NewInGames, RowTitle(ui.Focused));
        }
    }));

    [Fact]
    public void Back_from_a_games_page_lands_in_the_shelf_it_was_opened_from() => Headless.Run(() => Still(() =>
    {
        var ctx = new GamesContext { Library = State(Library()) };
        using var ui = new ShellUi();
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(ctx), ShellRoutes.Games);
        Cover(page.Layout.RowBlocks, "Installed", "steam:03").Focus(NavigationMethod.Directional);
        Headless.Settle();
        ui.Frame.Push(new Border { Child = new Button { Content = "details" } });
        Headless.Settle();
        ctx.Library.SetFavourite("steam:03", true); // on its page
        ui.Frame.GoBack();
        Headless.Settle();

        Assert.Equal("steam:03", (ui.Focused as Control)?.Tag);
        Assert.Equal("Installed", RowTitle(ui.Focused));
    }));

    private static GamesContext WithSteam(SteamActivitySnapshot activity, IReadOnlyList<SteamOwnedGame> owned, params Game[] games)
    {
        var steam = SteamActivityState.Fixed(activity, owned, new DryRunSteamClient(Serilog.Core.Logger.None));
        steam.Show(activity, owned); // later reads find this too
        return new GamesContext { Library = State(games), Steam = steam };
    }

    [Fact]
    public void A_download_that_ended_while_the_page_was_away_is_gone_on_the_way_back() => Headless.Run(() => Still(() =>
    {
        var a = SteamSamples.Activity();
        var ctx = WithSteam(a, [], Library());
        using var ui = new ShellUi();
        var page = (GamesSpacePage)ui.Show(new GamesSpacePage(ctx), ShellRoutes.Games);
        Assert.Equal(SteamTiles.DownloadsTitle, page.RowTitles[0]);
        ui.Frame.Push(new Border { Child = new Button { Content = "details" } });
        Headless.Settle();
        ctx.Steam!.Show(a with { Downloads = [] });
        ui.Frame.GoBack();
        Headless.Settle();
        Assert.DoesNotContain(SteamTiles.DownloadsTitle, page.RowTitles);
    }));

    [Fact]
    public void The_not_installed_view_drops_a_game_once_Steam_downloads_it() => Headless.Run(() => Still(() =>
    {
        var ctx = WithSteam(SteamActivitySnapshot.Empty, [new("504230", "Celeste", TimeSpan.Zero, null), new("620", "Portal 2", TimeSpan.Zero, null)], Library());
        using var ui = new ShellUi();
        var page = ui.Show(new GameGridPage(ctx, new GameView(GameSortOrder.Name, new GameFilter { InstalledOnly = false, NotInstalledOnly = true })), ShellRoutes.GameGrid);
        List<string?> Titles() => [.. page.GetVisualDescendants().OfType<CouchTile>().Where(t => t.Tag is string).Select(t => t.Title)];
        Assert.Equal(["Celeste", "Portal 2"], Titles());
        ctx.Steam!.Show(SteamActivitySnapshot.Empty with
        {
            Downloads = [new SteamAppStatus("504230", "Celeste", 1026, 1, 100, 0, 0)],
            Known = new HashSet<string>(StringComparer.Ordinal) { "504230" },
        });
        Headless.Settle();
        Assert.Equal(["Portal 2"], Titles());
    }));

    [Fact]
    public void The_Not_installed_chip_comes_when_Steam_tells_the_owned_games_after_the_grid_was_built() => Headless.Run(() => Still(() =>
    {
        var ctx = WithSteam(SteamActivitySnapshot.Empty, [], Library());
        using var ui = new ShellUi();
        var page = ui.Show(new GameGridPage(ctx, new GameView(GameSortOrder.Name, new GameFilter { InstalledOnly = true })), ShellRoutes.GameGrid);
        bool Chip() => page.GetVisualDescendants().OfType<CouchChip>().Any(c => Equals(c.Content, SteamTiles.NotInstalledTitle));
        Assert.False(Chip());
        ctx.Steam!.Show(SteamActivitySnapshot.Empty, [new("504230", "Celeste", TimeSpan.Zero, null)]);
        Headless.Settle();
        Assert.True(Chip());
    }));

    [Fact]
    public void Focus_goes_back_to_the_game_itself_when_two_shelves_have_one_name() => Headless.Run(() =>
    {
        static FloorShelf Shelf(params string[] ids)
        {
            var shelf = new FloorShelf(Couch.Core.Design.DesignTokens.Floor.Home, 400) { Title = "Installed" };
            shelf.SetCovers([.. ids.Select(i => new CouchTile { Title = i, Tag = i })]);
            return shelf;
        }
        var mine = Shelf("steam:01", "steam:02"); // a collection named as a row of Maru's own
        var own = Shelf("steam:05", "steam:06", "steam:07");
        using var ui = new ShellUi();
        ui.Show(new StackPanel { Children = { mine, own } });
        Assert.True(Couch.Shell.Pages.Games.Ui.FocusPlace([mine, own], new("Installed", 1, "steam:06", "steam:06", Live: true)));
        Assert.Equal("steam:06", (ui.Focused as Control)?.Tag);
    });

    [Fact]
    public void Home_shows_an_update_waiting_that_Steam_told_of_after_it_was_built() => Headless.Run(() => Still(() =>
    {
        var ctx = WithSteam(SteamActivitySnapshot.Empty, [], Library());
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        bool Badge(string id) => page.GetVisualDescendants().OfType<CouchMediaTile>().Any(t => Equals(t.Tag, id) && t.IsUpdatePending);
        Assert.False(Badge("steam:02"));
        ctx.Steam!.Show(SteamActivitySnapshot.Empty with { UpdatesPending = new HashSet<string>(StringComparer.Ordinal) { "02" } });
        Headless.Settle();
        Assert.True(Badge("steam:02"));
        Assert.True(page.TilesKeptLastBuild > 0); // only that game's covers are made again
        ctx.Steam!.Show(SteamActivitySnapshot.Empty);
        Headless.Settle();
        Assert.False(Badge("steam:02"));
    }));

    [Fact]
    public async Task A_library_that_opens_on_Try_again_gets_the_play_time_and_marks_from_then_on()
    {
        string dir = Directory.CreateTempSubdirectory("maru-hunt").FullName;
        try
        {
            var log = Serilog.Core.Logger.None;
            string db = Path.Combine(dir, "library.db");
            Couch.Library.Data.IGameLibrary current = new InMemoryGameLibrary([Steam("1", "One")]);
            var state = new GameLibraryState(current, null, () => Now, log, () => new Couch.Library.Data.SqliteGameLibrary(db, log));
            var marks = GameMarksState.For(current, log);
            var runnersLibrary = new CurrentGameLibrary(() => current);
            state.Reopened += opened => { current = opened; marks.Use(opened); };
            state.ReportUnreadable("locked");
            marks.SetRating("steam:1", 4); // while the library was away

            await state.TryAgainAsync();
            Assert.Null(state.Problem);
            runnersLibrary.Save(Steam("1", "One"));
            runnersLibrary.RecordPlay("steam:1", Now, TimeSpan.FromHours(2));
            marks.SetCompletion("steam:1", CompletionStatus.Playing);

            var again = new Couch.Library.Data.SqliteGameLibrary(db, log); // Maru started again
            Assert.Equal(TimeSpan.FromHours(2), again.Find("steam:1")!.PlayTime);
            var mark = GameMarksState.For(again, log).Of("steam:1");
            Assert.Equal((4, CompletionStatus.Playing), (mark.Rating, mark.Completion));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void With_every_game_hidden_the_grid_still_has_its_Hidden_chip()
    {
        var vm = new GameGridViewModel(State(Steam("1", "Only", hidden: true)));
        Assert.Empty(vm.Items);
        Assert.True(vm.ShowsChips);
    }

    [Fact]
    public async Task A_failed_ask_for_the_owned_games_is_tried_again_soon_not_six_hours_later()
    {
        var now = Now;
        int asked = 0;
        var state = new SteamActivityState(() => SteamActivitySnapshot.Empty,
            _ => Task.FromResult(++asked == 1 ? new SteamOwnedResult([], true, "Steam could not be reached") : new([new("1", "One", TimeSpan.Zero, null)], true, "")),
            new DryRunSteamClient(Serilog.Core.Logger.None), a => a(), Serilog.Core.Logger.None, utcNow: () => now);
        await state.RefreshAsync(askOwned: true);
        now += TimeSpan.FromSeconds(5);
        await state.RefreshAsync();
        Assert.Equal(1, asked); // not on every 5 s look
        now += TimeSpan.FromMinutes(11);
        await state.RefreshAsync();
        Assert.Equal(2, asked);
        Assert.Single(state.Owned);
        now += TimeSpan.FromHours(1);
        await state.RefreshAsync();
        Assert.Equal(2, asked); // answered: six hours
    }
}

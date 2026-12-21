using Couch.Library.Games;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Games;

public class GameTextTests
{
    [Theory]
    [InlineData(0, "Not played yet")]
    [InlineData(1, "1 minute")]
    [InlineData(45, "45 minutes")]
    [InlineData(60, "1 hour")]
    [InlineData(14 * 60 + 59, "14 hours")]
    public void Play_time_reads_naturally(int minutes, string expected) =>
        Assert.Equal(expected, GameText.PlayTime(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void Last_played_counts_calendar_days()
    {
        var utc = TimeZoneInfo.Utc;
        Assert.Equal("Never", GameText.LastPlayed(null, Now, utc));
        Assert.Equal("Today", GameText.LastPlayed(Now.Date.AddMinutes(1), Now, utc));
        Assert.Equal("Yesterday", GameText.LastPlayed(Now.Date.AddMinutes(-1), Now, utc));
        Assert.Equal("3 days ago", GameText.LastPlayed(Now.AddDays(-3), Now, utc));
        Assert.Equal("4 March", GameText.LastPlayed(new DateTime(2026, 3, 4, 10, 0, 0, DateTimeKind.Utc), Now, utc));
        Assert.Equal("4 March 2024", GameText.LastPlayed(new DateTime(2024, 3, 4, 10, 0, 0, DateTimeKind.Utc), Now, utc));
    }

    [Fact]
    public void The_details_line_is_sentence_case_and_leaves_out_what_is_unknown()
    {
        var never = Steam("1", "A");
        Assert.Equal("Steam", GameText.Details(never, Now, TimeZoneInfo.Utc));
        var played = Steam("2", "B", lastPlayed: Now.AddDays(-1), favourite: true, playTime: TimeSpan.FromHours(14));
        Assert.Equal("Steam · Played yesterday · 14 hours · Favourite", GameText.Details(played, Now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void The_details_line_reads_calmly_with_thousands_separated()
    {
        var much = Steam("3", "C", lastPlayed: Now.AddDays(-2), playTime: TimeSpan.FromHours(1300));
        Assert.Equal("Steam · Played 2 days ago · 1,300 hours", GameText.Details(much, Now, TimeZoneInfo.Utc));
        Assert.Equal("12,345 hours", GameText.PlayTime(TimeSpan.FromHours(12345)));
        // A date keeps its month's capital.
        var old = Steam("4", "D", lastPlayed: new DateTime(2025, 3, 12, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal("Steam · Played 12 March 2025", GameText.Details(old, Now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Apps_that_are_not_games_stay_out_of_home_and_the_grid_until_shown()
    {
        var wallpaper = Steam("431960", "Wallpaper Engine", Now.AddHours(-1)) with { Genres = ["Casual", "Indie", "Utilities", "Photo Editing"] };
        var lossless = Steam("993090", "Lossless Scaling", Now.AddHours(-2)) with { Genres = ["Utilities"] };
        var rivals = Steam("2767030", "Marvel Rivals", Now.AddHours(-3)) with { Genres = ["Racing", "Casual"] };
        var state = State(wallpaper, lossless, rivals);

        Assert.Equal(["Marvel Rivals"], GameQueries.ContinuePlaying(state.Games).Select(g => g.Name));
        Assert.Equal(["Marvel Rivals"], new HomeViewModel(state).Rows.SelectMany(r => r.Games).Select(g => g.Name).Distinct());
        var grid = new GameGridViewModel(state);
        Assert.Equal(["Marvel Rivals"], grid.Items.Select(g => g.Name));
        grid.ShowHidden = true;
        Assert.Equal(3, grid.Items.Count);
        Assert.Equal("Hidden", GameText.TileSubtitle(state.Find(wallpaper.Id)!));

        // X, Show in the library: back on Home; X, Hide: gone again.
        state.SetHidden(wallpaper.Id, false);
        Assert.Contains("Wallpaper Engine", GameQueries.ContinuePlaying(state.Games).Select(g => g.Name));
        state.SetHidden(wallpaper.Id, true);
        Assert.DoesNotContain("Wallpaper Engine", GameQueries.ContinuePlaying(state.Games).Select(g => g.Name));
    }
}

public class GameQueriesTests
{
    [Fact]
    public void Hidden_and_uninstalled_games_are_left_out()
    {
        var games = new[] { Steam("1", "A"), Steam("2", "B", hidden: true), Steam("3", "C", installed: false) };
        Assert.Equal(["A"], GameQueries.Visible(games).Select(g => g.Name));
        Assert.Equal(["A", "B"], GameQueries.Visible(games, includeHidden: true).Select(g => g.Name));
    }

    [Fact]
    public void Continue_playing_is_most_recent_first_and_only_played_games()
    {
        var games = new[] { Steam("1", "Old", Now.AddDays(-9)), Steam("2", "Never"), Steam("3", "New", Now.AddHours(-1)) };
        Assert.Equal(["New", "Old"], GameQueries.ContinuePlaying(games).Select(g => g.Name));
    }

    [Fact]
    public void Sorting_by_recently_played_puts_never_played_last_by_name()
    {
        var games = new[] { Steam("1", "b never"), Steam("2", "Old", Now.AddDays(-9)), Steam("3", "A never"), Steam("4", "New", Now) };
        Assert.Equal(["New", "Old", "A never", "b never"], GameQueries.Sorted(games, GameSort.RecentlyPlayed).Select(g => g.Name));
        Assert.Equal(["A never", "b never", "New", "Old"], GameQueries.Sorted(games, GameSort.Name).Select(g => g.Name));
    }

    [Fact]
    public void Artwork_is_only_local_files_that_exist()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string cover = Path.Combine(dir, "cover.jpg");
            File.WriteAllText(cover, "x");
            var game = Steam("1", "A") with
            {
                Artwork = new Couch.Library.Games.GameArtwork(Cover: cover, Hero: Path.Combine(dir, "gone.jpg"), Header: "https://example.invalid/h.jpg"),
            };
            Assert.Equal(cover, GameArt.Cover(game));
            Assert.Null(GameArt.Wide(game));            // hero missing on disk, header only a URL
            Assert.Equal(cover, GameArt.Shelf(game));   // falls back to the cover
            Assert.Null(GameArt.Cover(Steam("2", "B"))); // no art: the no-artwork tile
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

public class GameLibraryStateTests
{
    [Fact]
    public async Task An_empty_library_is_scanned_and_saved_on_first_load()
    {
        int scans = 0;
        var state = new GameLibraryState(new InMemoryGameLibrary(), _ => { scans++; return ScanOf(Steam("1", "A"), Steam("2", "B")); },
            () => Now, Serilog.Core.Logger.None);

        await state.LoadAsync();

        Assert.Equal(1, scans);
        Assert.Equal(["A", "B"], state.Games.Select(g => g.Name));
        Assert.False(state.IsRefreshing);
        Assert.Equal("2 added, 0 updated, 0 no longer installed, 0 unchanged", state.LastRefresh);
    }

    [Fact]
    public async Task A_saved_library_is_not_scanned_on_load()
    {
        int scans = 0;
        var state = new GameLibraryState(new InMemoryGameLibrary([Steam("1", "A")]), _ => { scans++; return ScanOf(); },
            () => Now, Serilog.Core.Logger.None);
        await state.LoadAsync();
        Assert.Equal(0, scans);
        Assert.Single(state.Games);
    }

    [Fact]
    public async Task Refresh_keeps_what_the_person_did_and_a_second_refresh_joins_the_first()
    {
        var gate = new ManualResetEventSlim();
        int scans = 0;
        var state = State(_ => { scans++; gate.Wait(); return ScanOf(Steam("1", "A renamed"), Steam("2", "New")); },
            Steam("1", "A", favourite: true, playTime: TimeSpan.FromHours(2)));
        var changes = 0;
        state.Changed += () => changes++;

        var first = state.RefreshAsync();
        var second = state.RefreshAsync();
        Assert.True(state.IsRefreshing);
        Assert.Same(first, second);
        gate.Set();
        await first;

        Assert.Equal(1, scans);
        Assert.False(state.IsRefreshing);
        var a = state.Find("steam:1")!;
        Assert.Equal("A renamed", a.Name);
        Assert.True(a.Favourite);
        Assert.Equal(TimeSpan.FromHours(2), a.PlayTime);
        Assert.NotNull(state.Find("steam:2"));
        Assert.True(changes >= 2); // refreshing started, then finished
    }

    [Fact]
    public async Task A_failing_scan_changes_nothing_and_says_so()
    {
        var state = State(_ => throw new IOException("disk gone"), Steam("1", "A"));
        var summary = await state.RefreshAsync();
        Assert.Null(summary);
        Assert.Equal("The library could not be refreshed.", state.LastRefresh);
        Assert.Single(state.Games);
    }

    [Fact]
    public void Favourite_and_hidden_are_saved_and_bump_the_version()
    {
        var state = State(Steam("1", "A"));
        int v = state.Version;
        state.SetFavourite("steam:1", true);
        state.SetHidden("steam:1", true);
        var a = state.Find("steam:1")!;
        Assert.True(a.Favourite);
        Assert.True(a.Hidden);
        Assert.Equal(v + 2, state.Version);
    }
}

public class GameGridViewModelTests
{
    private static GameLibraryState Library() => State(
        Steam("1", "Beta", Now.AddDays(-1)), Steam("2", "Alpha"), Steam("3", "Gamma", Now, favourite: true),
        Steam("4", "Hidden one", hidden: true), Steam("5", "Uninstalled", installed: false));

    [Fact]
    public void The_grid_shows_installed_games_a_to_z_without_hidden_ones()
    {
        var vm = new GameGridViewModel(Library());
        Assert.Equal(["Alpha", "Beta", "Gamma"], vm.Items.Select(g => g.Name));
        Assert.Equal("3 games", vm.CountText);
        Assert.Equal("Show hidden (1)", vm.HiddenLabel);
    }

    [Fact]
    public void Options_sort_filter_and_show_hidden()
    {
        var vm = new GameGridViewModel(Library());
        Assert.Equal("A to Z", vm.SortLabel);
        vm.NextSort();
        Assert.Equal("Recently played", vm.SortLabel);
        Assert.Equal(["Gamma", "Beta", "Alpha"], vm.Items.Select(g => g.Name));
        vm.Sort = GameSortOrder.Name;
        vm.ShowHidden = true;
        Assert.Equal(["Alpha", "Beta", "Gamma", "Hidden one"], vm.Items.Select(g => g.Name));
        vm.FavouritesOnly = true;
        Assert.Equal(["Gamma"], vm.Items.Select(g => g.Name));
    }

    [Fact]
    public void An_empty_grid_says_why()
    {
        var vm = new GameGridViewModel(State());
        Assert.Equal("No games found", vm.Empty!.Title);
        // The card says why; the count under the title does not say it again.
        Assert.Equal("", vm.CountText);
        vm.FavouritesOnly = true;
        Assert.Equal("No favourites yet", vm.Empty!.Title);
        Assert.Equal("", vm.CountText);
    }

    [Fact]
    public async Task While_looking_for_games_the_words_are_said_once()
    {
        // The first look: placeholder tiles, no card, so the count line says it.
        var gate = new ManualResetEventSlim();
        var first = State(_ => { gate.Wait(); return ScanOf(); });
        var firstScan = first.RefreshAsync();
        var vm = new GameGridViewModel(first);
        Assert.True(vm.FirstScan);
        Assert.Null(vm.Empty);
        Assert.Equal("Looking for your games…", vm.CountText);
        gate.Set();
        await firstScan;

        // A later look over an empty view: the card is titled "Looking for your games", the line is quiet.
        var again = new ManualResetEventSlim();
        var later = State(_ => { again.Wait(); return ScanOf(Steam("1", "A")); }, Steam("1", "A"));
        var scan = later.RefreshAsync();
        vm = new GameGridViewModel(later) { FavouritesOnly = true };
        Assert.Equal("Looking for your games", vm.Empty!.Title);
        Assert.Equal("", vm.CountText);
        again.Set();
        await scan;
    }
}

public class GameDetailsViewModelTests
{
    [Fact]
    public void Details_show_the_facts_and_toggle_favourite_and_hidden()
    {
        var state = State(Steam("1", "A", Now.AddDays(-1), playTime: TimeSpan.FromMinutes(90)));
        var vm = new GameDetailsViewModel(state, "steam:1", TimeZoneInfo.Utc);

        Assert.Equal("A", vm.Title);
        Assert.True(vm.CanPlay);
        Assert.Equal(
            [new("Last played", "Yesterday"), new GameFact("Store", "Steam")],
            vm.Facts);
        Assert.Equal([new GameFact("Added", "16 October 2026")], vm.MoreFacts);
        Assert.Equal("1 hour", vm.Details); // the time played is in the line under the name
        vm.SizeBytes = 104L << 30;
        vm.Hdr = true;
        Assert.Equal([new("Last played", "Yesterday"), new("Size", "104 GB"), new("HDR", "On"), new GameFact("Store", "Steam")], vm.Facts);
        Assert.Equal("Add to favourites", vm.FavouriteLabel);

        vm.ToggleFavourite();
        vm.ToggleHidden();
        Assert.True(state.Find("steam:1")!.Favourite);
        Assert.Equal("Remove favourite", vm.FavouriteLabel);
        Assert.Equal("Show game", vm.HideLabel);
    }

    [Theory]
    [InlineData(104L << 30, "104 GB")]
    [InlineData(1610612736L, "1.5 GB")]
    [InlineData(640L << 20, "640 MB")]
    [InlineData(1L, "1 MB")]
    public void Sizes_are_short(long bytes, string shown) => Assert.Equal(shown, GameText.Size(bytes));

    [Fact]
    public void What_steam_says_about_controllers_in_two_words()
    {
        static string? Of(params string[]? categories) =>
            GameText.ControllerSupport(Steam("1", "A") with { Info = new Couch.Library.Games.GameInfo { Categories = categories } });
        Assert.Equal("Full support", Of("Single-player", "Full controller support"));
        Assert.Equal("Partial support", Of("Partial Controller Support"));
        Assert.Null(Of("Single-player"));
        Assert.Null(Of(null));
    }

    [Fact]
    public void A_game_never_started_says_so_at_the_end_of_its_line()
    {
        var game = Steam("1", "Onimusha") with { Genres = ["Action"], Info = new Couch.Library.Games.GameInfo { Developer = "Capcom", ReleaseYear = 2026 } };
        Assert.Equal("Action · Capcom · 2026 · not started", GameText.PageLine(game));
        Assert.Equal("Not started", GameText.PageLine(Steam("1", "Onimusha")));
    }

    [Fact]
    public void A_folder_game_launches_by_executable_and_says_where_it_came_from()
    {
        var folder = Steam("x", "Indie") with
        {
            Id = "folder:indie", Store = Couch.Library.Games.GameStore.Folder, StoreId = "indie",
            Launch = new Couch.Library.Games.LaunchTarget(Executable: @"D:\Games\Indie\Indie.exe", WorkingDirectory: @"D:\Games\Indie"),
        };
        var vm = new GameDetailsViewModel(State(folder), "folder:indie");
        Assert.True(vm.CanPlay);
        Assert.Contains(new GameFact("Store", "PC"), vm.Facts);
        // The shelf's meta line names no store for it ("Game folder" read like a developer's word on the TV).
        var played = folder with { LastPlayedUtc = Now, PlayTime = TimeSpan.FromHours(1) };
        Assert.Equal("Played today · 1 hour", GameText.Details(played, Now, TimeZoneInfo.Utc));
        Assert.Equal("", GameText.Details(folder with { LastPlayedUtc = null, PlayTime = TimeSpan.Zero, StorePlayTime = TimeSpan.Zero }, Now, TimeZoneInfo.Utc));


        Assert.Null(GameArt.Cover(folder)); // no artwork yet: the no-artwork tile
    }

    [Fact]
    public void A_game_that_is_not_installed_cannot_be_played()
    {
        var vm = new GameDetailsViewModel(State(Steam("1", "A", installed: false)), "steam:1");
        Assert.False(vm.CanPlay);
        Assert.Null(new GameDetailsViewModel(State(), "steam:9").Game);
    }
}

public class HomeViewModelTests
{
    [Fact]
    public void Rows_leave_out_empty_ones_and_the_shelf_features_the_most_recent_game()
    {
        var vm = new HomeViewModel(State(Steam("1", "B", Now.AddDays(-2)), Steam("2", "A"), Steam("3", "C", Now)), TimeZoneInfo.Utc);

        Assert.Equal([HomeViewModel.Continue, HomeViewModel.NewInGames], vm.Rows.Select(r => r.Title));
        Assert.Equal(["C", "B"], vm.Rows[0].Continue.Select(g => g.Title));
        Assert.Equal("C", vm.Featured!.Name);
        Assert.Equal("Steam · Played today", vm.Shelf.Details);
    }

    [Fact]
    public void Focusing_a_game_features_it()
    {
        var state = State(Steam("1", "A"), Steam("2", "B", favourite: true));
        var vm = new HomeViewModel(state);
        Assert.Equal([HomeViewModel.NewInGames], vm.Rows.Select(r => r.Title));
        Assert.Equal("A", vm.Featured!.Name);
        Assert.True(vm.Feature(state.Find("steam:2")!));
        Assert.False(vm.Feature(state.Find("steam:2")!));
        Assert.Equal("B", vm.Shelf.Title);
    }

    [Fact]
    public void A_second_pad_puts_play_together_first_and_its_going_restores_the_order()
    {
        var coop = Steam("1", "It Takes Two", Now.AddDays(-3)) with { Info = new GameInfo { Categories = ["Shared/Split Screen Co-op"] } };
        var solo = Steam("2", "Solo", Now);
        var never = Steam("3", "Overcooked", null) with { Info = new GameInfo { Categories = ["Local Co-op"] } };
        int pads = 1;
        var vm = new HomeViewModel(State(coop, solo, never), TimeZoneInfo.Utc, pads: () => pads);
        var alone = vm.Rows.Select(r => r.Title).ToList();
        Assert.DoesNotContain(HomeViewModel.PlayTogetherRow, alone);

        pads = 2;
        Assert.True(vm.Together);
        Assert.Equal(HomeViewModel.PlayTogetherRow, vm.Rows[0].Title);
        Assert.Equal(["It Takes Two", "Overcooked"], vm.Rows[0].Games.Select(g => g.Name)); // played first, then the rest
        Assert.Equal(alone, vm.Rows.Skip(1).Select(r => r.Title));

        pads = 1;
        Assert.Equal(alone, vm.Rows.Select(r => r.Title));
    }

    [Fact]
    public void Play_together_is_left_out_without_co_op_games()
    {
        var vm = new HomeViewModel(State(Steam("1", "Solo", Now)), TimeZoneInfo.Utc, pads: () => 3);
        Assert.DoesNotContain(HomeViewModel.PlayTogetherRow, vm.Rows.Select(r => r.Title));
    }

    [Fact]
    public void Your_watchlist_sits_under_continue_and_is_left_out_when_empty()
    {
        var state = State(Steam("1", "A"));
        var films = new FakeFilms(2, continuing: 1);
        var vm = new HomeViewModel(state, films: () => films);
        Assert.DoesNotContain(HomeViewModel.WatchlistRow, vm.Rows.Select(r => r.Title));
        films.Listed.Add(new HomeFilm(7, "Heat", "1995", "Film · 1995", null) { Key = "film:7" });
        vm = new HomeViewModel(state, films: () => films);
        var titles = vm.Rows.Select(r => r.Title).ToList();
        Assert.Equal(titles.IndexOf(HomeViewModel.Continue) + 1, titles.IndexOf(HomeViewModel.WatchlistRow));
        Assert.Equal(["Heat"], vm.Rows.Single(r => r.Title == HomeViewModel.WatchlistRow).Films.Select(f => f.Title));
    }

    internal sealed class FakeFilms(int count, int continuing = 0) : IHomeFilms
    {
        public List<string> Opened { get; } = [];
        public List<string> Details { get; } = [];
        public List<string> Watched { get; } = [];
        public int SpaceOpened { get; private set; }

        /// <summary>When each show was last played: a day ago, then an hour earlier each.</summary>
        public Func<int, DateTime> PlayedAt { get; set; } = i => Now.AddDays(-1).AddHours(-i);

        public IReadOnlyList<HomeFilm> ContinueWatching() =>
            [.. Enumerable.Range(1, continuing).Where(i => !Watched.Contains($"episode:{100 + i}")).Select(i => new HomeFilm(100 + i, $"Show {i:00}", "S1 · E2", "S1 · E2", null)
            {
                Key = $"episode:{100 + i}", Plays = true, Progress = 0.5,
                About = new Couch.Core.Browse.ContinueCandidate(Couch.Core.Browse.ContinueCandidate.ShowKey(i), Couch.Core.Browse.ContinueKind.Episode, PlayedAt(i)),
                DetailsTarget = $"show:{i}", WatchTarget = $"episode:{100 + i}",
            })];
        public void OpenDetails(HomeFilm item) => Details.Add((string)item.DetailsTarget!);
        public void MarkWatched(HomeFilm item) => Watched.Add((string)item.WatchTarget!);
        public IReadOnlyList<HomeFilm> RecentlyAdded() =>
            [.. Enumerable.Range(1, count).Select(i => new HomeFilm(i, $"Film {i:00}", "1999", "Film · 1999", null) { Rating = "15" })];
        public void Open(HomeFilm item) => Opened.Add(item.Key);
        /// <summary>The watchlist's films (none unless a test sets it).</summary>
        public List<HomeFilm> Listed { get; } = [];
        public IReadOnlyList<HomeFilm> Watchlist() => Listed;
        public void OpenSpace() => SpaceOpened++;
        public void LoadArt(HomeFilm film, Avalonia.Controls.Control tile, Action<Avalonia.Media.IImage?> set) { }
        /// <summary>The shelf pictures asked for, answered when the test says.</summary>
        public List<(HomeFilm Film, Action<Avalonia.Media.IImage?> Answer)> ShelfArt { get; } = [];
        public void LoadShelfArt(HomeFilm film, Action<Avalonia.Media.IImage?> set) => ShelfArt.Add((film, set));
    }

    [Fact]
    public void Home_is_up_next_from_both_spaces_and_each_title_says_its_space()
    {
        var state = State(
            Steam("1", "Old", Now.AddDays(-9)) with { AddedUtc = Now.AddDays(-300) },
            Steam("2", "New") with { AddedUtc = Now.AddDays(-1) },
            Steam("3", "Middle", Now.AddDays(-2)) with { AddedUtc = Now.AddDays(-50) },
            Steam("431960", "Wallpaper Engine", Now) with { AddedUtc = Now, Genres = ["Utilities"] });
        var vm = new HomeViewModel(state, TimeZoneInfo.Utc, () => new FakeFilms(3, continuing: 2));

        Assert.Equal(["Continue", "Recently added to Games", "Recently added to Watch"], vm.Rows.Select(r => r.Title));
        Assert.Equal([HomeSpace.Continue, HomeSpace.Games, HomeSpace.Watch], vm.Rows.Select(r => r.Space));
        // One row, most recent activity first: the shows a day ago, then the games; no apps.
        Assert.Equal(["Show 01", "Show 02", "Middle", "Old"], vm.Rows[0].Continue.Select(c => c.Title));
        Assert.Equal(["New", "Middle", "Old"], vm.Rows[1].Games.Select(g => g.Name)); // newest first, no apps
        Assert.Equal(["Film 01", "Film 02", "Film 03"], vm.Rows[2].Films.Select(f => f.Title));
        Assert.DoesNotContain(vm.Rows, r => r.Games.Any(g => g.Name == "Wallpaper Engine"));
        Assert.DoesNotContain(vm.Rows[0].Continue, c => c.Title == "Wallpaper Engine");
        // No "All games" row any more: the library lives in its space.
        Assert.DoesNotContain(vm.Rows, r => r.Title == "All games");
    }

    [Fact]
    public void Empty_rows_and_a_missing_media_library_are_left_out_and_rows_stay_short()
    {
        var state = State(Steam("1", "Never played"));
        Assert.Equal([HomeViewModel.NewInGames], new HomeViewModel(state).Rows.Select(r => r.Title));              // no media library
        Assert.Equal([HomeViewModel.NewInGames], new HomeViewModel(state, null, () => new FakeFilms(0)).Rows.Select(r => r.Title)); // nothing in it
        var many = new HomeViewModel(state, null, () => new FakeFilms(HomeViewModel.RowLimit + 5)).Rows.Single(r => r.IsFilms);
        Assert.Equal(HomeViewModel.RowLimit, many.Films.Count);
        Assert.True(many.More); // the Watch space has the rest
    }

    [Fact]
    public async Task With_no_games_the_shelf_says_what_is_happening()
    {
        var gate = new ManualResetEventSlim();
        var state = State(_ => { gate.Wait(); return ScanOf(); });
        var vm = new HomeViewModel(state);
        Assert.Equal("No games yet", vm.Shelf.Title);
        var refresh = state.RefreshAsync();
        Assert.Equal("Looking for your games", vm.Shelf.Title);
        gate.Set();
        await refresh;
        Assert.Null(vm.Shelf.Game);
        Assert.Empty(vm.Rows);
    }

}

public class ShellRoutesTests
{
    [Fact]
    public void Routes_register_with_one_line_and_unknown_ones_are_reported()
    {
        var routes = new ShellRoutes();
        HomeRoutes.Register(routes);
        Assert.True(routes.Has(ShellRoutes.Home));
        Assert.True(routes.Has(ShellRoutes.Games));
        Assert.True(routes.Has("GAMES/DETAILS"));
        Assert.False(routes.Has(ShellRoutes.Media));
        routes.Add(ShellRoutes.Media, (_, _) => throw new NotImplementedException());
        Assert.True(routes.Has(ShellRoutes.Media));
        Assert.Equal("Watch", ShellRoutes.DisplayName(ShellRoutes.Media)); // the Watch space
    }
}

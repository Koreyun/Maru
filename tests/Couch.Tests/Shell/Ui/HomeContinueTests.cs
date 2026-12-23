using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Media.Data;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Media;
using Couch.Tests.Shell.Media;
using static Couch.Tests.Shell.Games.GamesTestData;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Home's one Continue row (FEATURE-RESEARCH item 2) over a real (in-memory) media library, and
/// bug hunt item A: Home's film rows come when the media library opens after Home was built, and
/// follow what was watched (the player saves a play state while Home is away; a mark from X while
/// it is shown).
/// </summary>
public sealed class HomeContinueTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private readonly MediaChanges _changes = new();

    public void Dispose() => _w.Dispose();

    private const string Alien = @"Films\Alien (1979)\Alien (1979).mkv";
    private const string Heat = @"Films\Heat (1995)\Heat (1995).mkv";
    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Ep2 = @"Shows\Severance\Season 1\Severance S01E02.mkv";
    private const string Ep5 = @"Shows\Severance\Season 2\Severance S02E05.mkv";
    private const string Ep4 = @"Shows\Severance\Season 2\Severance S02E04.mkv";

    private MediaShell Shell()
    {
        var scan = new BackgroundMediaScan([MediaWorld.Root], (_, _) => Task.CompletedTask, a => a(), Serilog.Core.Logger.None);
        return new MediaShell(_w.Db, scan, new FakePlayerFactory(), new ArtworkLoader(Serilog.Core.Logger.None), Serilog.Core.Logger.None) { Changes = _changes };
    }

    /// <summary>Two games played (two and five days before <see cref="Now"/>), one hidden, one never played; a film and a show part-way.</summary>
    private (GamesContext Ctx, MediaShell Media) World(Func<IHomeFilms?>? films = null)
    {
        _w.Add(Alien, Heat, Ep1, Ep2, Ep4, Ep5);
        _w.Played(Alien, resume: 2530, duration: 7020, count: 0, Now.AddDays(-1));
        _w.Played(Ep1, resume: null, duration: 3000, count: 1, Now.AddDays(-3));
        _w.Played(Ep4, resume: null, duration: 3000, count: 1, Now.AddHours(-6));
        var media = Shell();
        var home = new MediaHomeFilms(media, () => { });
        var ctx = new GamesContext
        {
            Library = State(
                Steam("1", "Hades", Now.AddDays(-2)),
                Steam("2", "Celeste", Now.AddDays(-5)),
                Steam("3", "Hidden one", Now.AddHours(-1), hidden: true),
                Steam("4", "Never played")),
            Films = films ?? (() => home),
            FilmChanges = _changes,
        };
        return (ctx, media);
    }

    private static List<CouchTile> ContinueTiles(HomePage page) =>
        [.. page.Layout.RowBlocks[0].GetVisualDescendants().OfType<CouchTile>()];

    private static string? RowTitle(HomePage page, int row) =>
        page.Layout.RowBlocks[row].Title;

    [Fact]
    public void One_row_holds_games_films_and_next_episodes_most_recent_first() => Headless.Run(() =>
    {
        var (ctx, _) = World();
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        Assert.Equal(HomeViewModel.Continue, RowTitle(page, 0));
        var tiles = ContinueTiles(page);
        // Severance six hours ago (its next episode, S2 · E5), Alien a day ago, then the games; no hidden game.
        Assert.Equal(["Severance", "Alien", "Hades", "Celeste"], tiles.Select(t => t.Title));
        var episode = Assert.IsType<CouchMediaTile>(tiles[0]);
        Assert.Equal("S2 · E5", episode.Subtitle);
        var film = Assert.IsType<CouchMediaTile>(tiles[1]);
        Assert.Equal(2530 / 7020.0, film.Progress!.Value, 3);
        Assert.Equal("1 h 15 min left", film.Subtitle);
        // The same cover size for all; A plays or resumes (a game here cannot be played: Details).
        Assert.All(tiles, t => Assert.Equal(new Avalonia.Size(T.Floor.Home.Width, T.Floor.Home.Height), t.Bounds.Size));
        Assert.Equal(["Play", "Play", "Details", "Details"], tiles.Select(t => HintText.GetActivate(t)));
        // The spaces' own rows follow, and there is no Continue playing or Continue watching any more.
        Assert.Equal(HomeViewModel.NewInGames, RowTitle(page, 1));
        Assert.DoesNotContain(page.Layout.RowBlocks, b => b.Title is "Continue playing" or "Continue watching");
    });

    [Fact]
    public void Film_rows_come_when_the_media_library_opens_after_home_was_built() => Headless.Run(() =>
    {
        // Bug hunt item A: MediaShell is made after Home is built, so its rows were missing until a game changed.
        IHomeFilms? films = null;
        var (ctx, media) = World(() => films);
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        Assert.Equal(["Hades", "Celeste"], ContinueTiles(page).Select(t => t.Title));
        Assert.DoesNotContain(page.Layout.RowBlocks, b => b.Title == HomeViewModel.NewInWatch);

        films = new MediaHomeFilms(media, () => { });
        _changes.Changed("media library opened");
        Headless.Settle();
        Assert.Equal(["Severance", "Alien", "Hades", "Celeste"], ContinueTiles(page).Select(t => t.Title));
        Assert.Contains(page.Layout.RowBlocks, b => b.Title == HomeViewModel.NewInWatch);
    });

    [Fact]
    public void A_film_watched_after_the_last_game_keeps_focus_when_the_films_arrive() => Headless.Run(() =>
    {
        // Sinners (2026-11-19): the films arrived after Home was built and focus went to the most
        // recent game, the row's second tile, so the row scrolled the film off its left edge.
        IHomeFilms? films = null;
        var (ctx, media) = World(() => films);
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        films = new MediaHomeFilms(media, () => { });
        _changes.Changed("media library opened");
        Headless.Settle();
        var first = ContinueTiles(page)[0];
        Assert.Equal("Severance", first.Title);
        // In sight: the row starts at it (focus on it, or still on the shelf's buttons, where Home starts).
        var row = first.GetVisualAncestors().OfType<Avalonia.Controls.ScrollViewer>().First();
        Assert.Equal(0, row.Offset.X);
        var focused = FocusController.Focused(page) as Avalonia.Controls.Control;
        Assert.True(ReferenceEquals(first, focused) || ReferenceEquals(FocusController.StartOf(page), focused));
    });

    [Fact]
    public void B_at_start_asks_to_return_home_after_the_films_arrive() => Headless.Run(() =>
    {
        // tvOS Back (a9ce1e3): focus left on the shelf's buttons when the films arrive, so the
        // first B asks "Return home?" instead of moving to the top.
        IHomeFilms? films = null;
        var (ctx, media) = World(() => films);
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        var start = ui.Focused;
        films = new MediaHomeFilms(media, () => { });
        _changes.Changed("media library opened");
        Headless.Settle();
        Assert.Same(start, ui.Focused);
        Assert.True(ui.Press(NavAction.Back));
        Assert.True(ui.Frame.HasOverlay);
    });

    [Fact]
    public void Watching_a_film_updates_the_row_when_home_is_shown_again() => Headless.Run(() =>
    {
        var (ctx, media) = World();
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        Assert.Equal(2530 / 7020.0, ((CouchMediaTile)ContinueTiles(page)[1]).Progress!.Value, 3);

        // The player is on top (Home away) and saves where it stopped, as PlayerViewModel does.
        ui.Navigate("player");
        media.Library.SavePlayState(_w.FileId(Alien), new PlayState(5000, 7020, 0, Now));
        ui.Press(NavAction.Back);
        Assert.Same(page, ui.Frame.CurrentPage);
        var tiles = ContinueTiles(page);
        Assert.Equal("Alien", tiles[0].Title); // watched just now: first
        Assert.Equal(5000 / 7020.0, ((CouchMediaTile)tiles[0]).Progress!.Value, 3);

        // Watched to the end: it leaves Continue.
        ui.Navigate("player");
        media.Library.SavePlayState(_w.FileId(Alien), new PlayState(null, 7020, 1, Now.AddMinutes(5)));
        ui.Press(NavAction.Back);
        Assert.DoesNotContain(ContinueTiles(page), t => t.Title == "Alien");
        Assert.Equal(["Severance", "Hades", "Celeste"], ContinueTiles(page).Select(t => t.Title));
    });

    [Fact]
    public void X_offers_details_mark_as_watched_and_remove_and_B_closes_it_where_it_was() => Headless.Run(() =>
    {
        var (ctx, _) = World();
        using var ui = new ShellUi();
        var page = (HomePage)ui.Show(new HomePage(ctx));
        var severance = ContinueTiles(page)[0];
        severance.Focus(Avalonia.Input.NavigationMethod.Directional);
        Assert.True(ui.Press(NavAction.X));
        var sheet = Assert.IsType<CouchSheet>(ui.Frame.TopOverlay);
        // An episode leads to its show; not started, so A already plays it from the start.
        Assert.Equal(["Go to show", HomePage.MarkAsWatched, HomePage.RemoveFromContinue], sheet.Rows.Select(r => r.Title));

        // B closes the options and nothing else: Home, the same tile.
        ui.Press(NavAction.Back);
        Assert.Null(ui.Frame.TopOverlay);
        Assert.Same(page, ui.Frame.CurrentPage);
        Assert.Equal("Severance", ((CouchTile)ui.Focused!).Title);

        // Mark as watched: S2 · E5 is watched, the show is done, it leaves the row.
        ui.Press(NavAction.X);
        sheet = (CouchSheet)ui.Frame.TopOverlay!;
        sheet.Rows.Single(r => r.Title == HomePage.MarkAsWatched).Focus(Avalonia.Input.NavigationMethod.Directional);
        ui.Press(NavAction.Activate);
        Headless.Settle();
        Assert.Equal(1, _w.State(Ep5).PlayCount);
        Assert.Equal(["Alien", "Hades", "Celeste"], ContinueTiles(page).Select(t => t.Title));
        Assert.Equal("Alien", ((CouchTile)ui.Focused!).Title); // the neighbour has the focus

        // A film stopped part-way can start over.
        Assert.Equal(["Play from start", "Details", HomePage.MarkAsWatched, HomePage.RemoveFromContinue],
            page.OptionsFor(ContinueTiles(page)[0])!.Value.Choices.Select(c => c.Title));

        // A game's options: Details and Remove from Continue (nothing to mark).
        ContinueTiles(page)[1].Focus(Avalonia.Input.NavigationMethod.Directional);
        ui.Press(NavAction.X);
        sheet = (CouchSheet)ui.Frame.TopOverlay!;
        Assert.Equal(["Details", HomePage.RemoveFromContinue], sheet.Rows.Select(r => r.Title));
        sheet.Rows[1].Focus(Avalonia.Input.NavigationMethod.Directional);
        ui.Press(NavAction.Activate);
        Headless.Settle();
        Assert.Equal(["Alien", "Celeste"], ContinueTiles(page).Select(t => t.Title));
        Assert.True(ctx.Continue.All.ContainsKey("game:steam:1"));
    });

    [Fact]
    public void Removed_stays_removed_until_played_again() => Headless.Run(() =>
    {
        var (ctx, media) = World();
        var vm = new HomeViewModel(ctx.Library, TimeZoneInfo.Utc, ctx.Films, ctx.Continue);
        var alien = vm.ContinueItems().Single(i => i.Title == "Alien");
        ctx.Continue.Remove(alien.About, Now);
        Assert.DoesNotContain(vm.ContinueItems(), i => i.Title == "Alien");
        // Built again (a scan, a restart): still away.
        Assert.DoesNotContain(new HomeViewModel(ctx.Library, TimeZoneInfo.Utc, ctx.Films, ctx.Continue).ContinueItems(), i => i.Title == "Alien");
        // Played again: back at the front, and the removal is spent.
        media.Library.SavePlayState(_w.FileId(Alien), new PlayState(3000, 7020, 0, Now.AddMinutes(1)));
        Assert.Equal("Alien", vm.ContinueItems()[0].Title);
        vm.ForgetSpentRemovals();
        Assert.Empty(ctx.Continue.All);
    });

    [Fact]
    public void A_film_not_started_or_watched_and_a_show_with_nothing_left_are_not_in_continue() => Headless.Run(() =>
    {
        var (ctx, _) = World();
        _w.Played(Ep2, resume: null, duration: 3000, count: 1, Now.AddHours(-7));
        _w.Played(Ep5, resume: null, duration: 3000, count: 1, Now.AddHours(-5));
        var titles = new HomeViewModel(ctx.Library, TimeZoneInfo.Utc, ctx.Films, ctx.Continue).ContinueItems().Select(i => i.Title).ToList();
        Assert.Equal(["Alien", "Hades", "Celeste"], titles); // Heat never started; Severance all watched
    });
}

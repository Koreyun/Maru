using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Media;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// When only the films change (they arrive just after Maru's first frame), Home moves the games'
/// tiles into the new rows instead of making them again (on a published build the rebuild held
/// the interface thread about 100 ms, 75 ms with the tiles kept).
/// </summary>
public class HomeKeepsTilesTests
{
    [Fact]
    public void Films_arriving_keep_the_games_tiles_and_a_games_change_makes_them_again() => Headless.Run(() =>
    {
        var changes = new MediaChanges();
        var films = new Couch.Tests.Shell.Games.HomeViewModelTests.FakeFilms(3, continuing: 1);
        bool filmsIn = false;
        var ctx = new GamesContext
        {
            Library = State(Steam("1", "Hades", Now.AddDays(-1)), Steam("2", "Celeste", Now.AddDays(-3)), Steam("3", "Tunic")),
            Films = () => filmsIn ? films : null,
            FilmChanges = changes,
        };
        using var ui = new ShellUi();
        var home = (HomePage)ui.Show(new HomePage(ctx));
        CouchTile Tile(string id) => home.GetVisualDescendants().OfType<CouchTile>().First(t => (t.Tag as string) == id);
        var hades = Tile("steam:1");

        filmsIn = true;
        changes.Changed("media library opened");
        Headless.Settle();
        Assert.True(home.TilesKeptLastBuild > 0);
        Assert.Same(hades, Tile("steam:1")); // the same tile, moved over
        Assert.Contains(home.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>(), t => t.Text == "Film 01"); // the films are in

        ctx.Library.SetFavourite("steam:2", true); // the games' library changed
        Headless.Settle();
        Assert.Equal(0, home.TilesKeptLastBuild); // the games changed: made again with what is new
        Assert.NotSame(hades, Tile("steam:1"));
    });

    [Fact]
    public void A_change_to_films_home_does_not_show_leaves_every_cover_and_the_focus_as_they_are() => Headless.Run(() =>
    {
        var changes = new MediaChanges();
        var films = new Couch.Tests.Shell.Games.HomeViewModelTests.FakeFilms(3, continuing: 1);
        var ctx = new GamesContext
        {
            Library = State(Steam("1", "Hades", Now.AddDays(-1)), Steam("2", "Celeste", Now.AddDays(-3))),
            Films = () => films,
            FilmChanges = changes,
        };
        using var ui = new ShellUi();
        var home = (HomePage)ui.Show(new HomePage(ctx));
        Avalonia.Controls.Control Film(string key) => home.GetVisualDescendants().OfType<CouchMediaTile>().First(t => (t.Tag as string) == key);
        var first = Film("film:1");

        changes.Changed("plex logos");
        Headless.Settle();
        Assert.Same(first, Film("film:1"));

        films.Watched.Add("episode:101"); // gone from Continue: that Home does show
        changes.Changed("play state saved");
        Headless.Settle();
        Assert.NotSame(first, Film("film:1"));
        Assert.DoesNotContain(home.GetVisualDescendants().OfType<CouchMediaTile>(), t => (t.Tag as string) == "episode:101");
    });

    [Fact]
    public void Rows_are_the_same_only_when_every_film_shows_and_does_the_same()
    {
        static IReadOnlyList<HomeRow> Rows(HomeFilm film) => [new HomeRow("Recently added to Watch", HomeSpace.Watch, []) { Films = [film] }];
        static HomeFilm Film() => new(1, "Heat", "1995", "Film · 1995", null) { Target = new OpenFilm(1), WatchTarget = new SetWatched([4L, 5L], true) };
        Assert.True(HomeRowsSame.Same(Rows(Film()), Rows(Film())));
        Assert.False(HomeRowsSame.Same(Rows(Film()), Rows(Film() with { Logo = "logo.png" })));
        Assert.False(HomeRowsSame.Same(Rows(Film()), Rows(Film() with { Progress = 0.4 })));
        Assert.False(HomeRowsSame.Same(Rows(Film()), Rows(Film() with { Target = new OpenFilm(2) })));
        Assert.False(HomeRowsSame.Same(Rows(Film()), Rows(Film() with { WatchTarget = new SetWatched([4L], true) })));
        Assert.False(HomeRowsSame.Same(Rows(Film()), []));
    }
}

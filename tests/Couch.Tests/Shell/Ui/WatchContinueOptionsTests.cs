using Avalonia.VisualTree;
using Couch.Core.Browse;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Media;
using Couch.Tests.Shell.Media;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// X in Watch's Continue watching (the owner, 2026-12-22): an episode offered only "Resume from",
/// with no way to its show. It has Go to show, Play from start, Mark as watched and Remove from
/// Continue, and what is removed is gone from Home and Watch alike until it is played again.
/// </summary>
public sealed class WatchContinueOptionsTests : IDisposable
{
    private const string Alien = @"Films\Alien (1979)\Alien (1979).mkv";
    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Ep2 = @"Shows\Severance\Season 1\Severance S01E02.mkv";
    private const string Ep3 = @"Shows\Severance\Season 1\Severance S01E03.mkv";

    private readonly MediaWorld _w = new();
    private readonly ContinueRemovals _removals = ContinueRemovals.InMemory();
    private readonly List<object> _opened = [];

    public void Dispose() => _w.Dispose();

    /// <summary>A film and an episode stopped part-way.</summary>
    private MediaShell Shell(bool removals = true)
    {
        _w.Add(Alien, Ep1, Ep2, Ep3);
        _w.Played(Alien, resume: 2530, duration: 7020, count: 0, _w.Now.AddDays(-1));
        _w.Played(Ep1, resume: null, duration: 3000, count: 1, _w.Now.AddHours(-7));
        _w.Played(Ep2, resume: 1200, duration: 3000, count: 0, _w.Now.AddHours(-6));
        var scan = new BackgroundMediaScan([MediaWorld.Root], (_, _) => Task.CompletedTask, a => a(), Serilog.Core.Logger.None);
        return new MediaShell(_w.Db, scan, new FakePlayerFactory(), new ArtworkLoader(Serilog.Core.Logger.None), Serilog.Core.Logger.None)
        {
            UtcNow = () => _w.Now,
            Navigate = _opened.Add,
            Removals = removals ? () => _removals : null,
        };
    }

    private static CouchMediaTile Tile(MediaHomePage page, MediaTileKind kind) =>
        page.Layout!.RowBlocks[0].GetVisualDescendants().OfType<CouchMediaTile>().First(t => t.Tag is (MediaTileKind k, long) && k == kind);

    private static IReadOnlyList<MenuChoice> Options(MediaHomePage page, MediaTileKind kind) => page.OptionsFor(Tile(page, kind))!.Value.Choices;

    private static IEnumerable<string> Continuing(MediaShell shell) =>
        WatchRows.ContinueWatching(shell.Library.Films(), shell.Library.Shows(), shell.Rules, shell.IsRemoved).Select(t => t.Title);

    [Fact]
    public void An_episode_leads_to_its_show_and_can_start_over_be_marked_or_removed() => Headless.Run(() =>
    {
        var shell = Shell();
        using var ui = new ShellUi();
        var page = (MediaHomePage)ui.Show(new MediaHomePage(shell), ShellRoutes.Media);
        var options = Options(page, MediaTileKind.Episode);
        Assert.Equal(["Resume from 20:00", "Play from start", "Go to show", "Mark as watched", HomePage.RemoveFromContinue], options.Select(c => c.Title));

        options.Single(c => c.Title == "Go to show").Choose();
        Assert.IsType<ShowPage>(Assert.Single(_opened));
        var start = Assert.IsType<Play>(WatchRows.Continuing(shell.Library.Films(), shell.Library.Shows(), shell.Rules)[0].FromStart);
        Assert.Equal(_w.FileId(Ep2), start.Request.FileId);
        Assert.Null(start.Request.StartAt);
    });

    [Fact]
    public void Marked_as_watched_the_next_episode_takes_its_place_with_nothing_to_start_over() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = (MediaHomePage)ui.Show(new MediaHomePage(Shell()), ShellRoutes.Media);
        Options(page, MediaTileKind.Episode).Single(c => c.Title == "Mark as watched").Choose();
        Headless.Settle();
        Assert.True(_w.State(Ep2).Watched);
        Assert.Equal(["Play", "Go to show", "Mark as watched", HomePage.RemoveFromContinue], Options(page, MediaTileKind.Episode).Select(c => c.Title));
    });

    [Fact]
    public void Removed_in_Watch_or_on_Home_it_is_gone_until_played_again() => Headless.Run(() =>
    {
        var shell = Shell();
        using var ui = new ShellUi();
        var page = (MediaHomePage)ui.Show(new MediaHomePage(shell), ShellRoutes.Media);
        int before = shell.Changes.Version;
        Options(page, MediaTileKind.Episode).Single(c => c.Title == HomePage.RemoveFromContinue).Choose();
        Headless.Settle();
        Assert.Equal(["Alien"], Continuing(shell));
        Assert.True(shell.Changes.Version > before, "Home, asleep under Watch, compares this when it wakes");
        Assert.DoesNotContain(page.Layout!.RowBlocks[0].GetVisualDescendants().OfType<CouchMediaTile>(), t => t.Tag is (MediaTileKind.Episode, long));

        // Home's own removal, by the same store.
        var film = WatchRows.Continuing(shell.Library.Films(), shell.Library.Shows(), shell.Rules).Single(c => c.About.Kind == ContinueKind.Film);
        _removals.Remove(film.About, _w.Now);
        Assert.Empty(Continuing(shell));

        _w.Played(Ep2, resume: 1500, duration: 3000, count: 0, _w.Now.AddHours(1));
        Assert.Equal(["Severance"], Continuing(shell));
    });

    [Fact]
    public void A_film_can_be_removed_only_where_it_carries_on() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = (MediaHomePage)ui.Show(new MediaHomePage(Shell()), ShellRoutes.Media);
        var options = Options(page, MediaTileKind.Film).Select(c => c.Title).ToList();
        // Among the first rows: what does not fit a sheet goes behind More.
        Assert.Equal(["Play from start", "Details", HomePage.RemoveFromContinue], options.Skip(1).Take(3));
        var added = page.Layout!.RowBlocks.Single(b => b.Title == "Recently added").Covers.First(t => t.Tag is (MediaTileKind.Film, long));
        Assert.DoesNotContain(HomePage.RemoveFromContinue, page.OptionsFor(added)!.Value.Choices.Select(c => c.Title));
    });

    [Fact]
    public void With_nowhere_to_keep_removals_removing_is_not_offered() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = (MediaHomePage)ui.Show(new MediaHomePage(Shell(removals: false)), ShellRoutes.Media);
        Assert.DoesNotContain(HomePage.RemoveFromContinue, Options(page, MediaTileKind.Episode).Select(c => c.Title));
    });
}

using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;
using Couch.Tests.Shell.Media;

namespace Couch.Tests.Shell.Ui;

/// <summary>Several versions of one film on screen (FEATURE-RESEARCH item 34): one poster, X → Choose version, B back where it was.</summary>
public sealed class FilmVersionScreensTests : IDisposable
{
    private readonly MediaWorld _w = new();

    public void Dispose() => _w.Dispose();

    private MediaShell Shell()
    {
        _w.Add(@"Films\Alien (1979)\Alien (1979) 1080p.mkv", @"Films\Alien (1979)\Alien (1979) 2160p DV.mkv",
            @"Films\Alien (1979) Directors Cut\Alien (1979) Directors Cut 720p.mkv", @"Films\Heat (1995)\Heat (1995).mkv");
        var scan = new BackgroundMediaScan([MediaWorld.Root], (_, _) => Task.CompletedTask, a => a(), Serilog.Core.Logger.None);
        return new MediaShell(_w.Db, scan, new FakePlayerFactory(), new ArtworkLoader(Serilog.Core.Logger.None), Serilog.Core.Logger.None);
    }

    [Fact]
    public void One_poster_and_X_offers_choose_version_with_each_version_on_its_own_line() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var grid = (MediaGridPage)ui.Show(new MediaGridPage(Shell(), MediaGridKind.Films), ShellRoutes.Films);
        var tiles = grid.GetVisualDescendants().OfType<CouchMediaTile>().ToList();
        Assert.Equal(["Alien", "Heat"], tiles.Select(t => t.Title));

        tiles[0].Focus(Avalonia.Input.NavigationMethod.Directional);
        Assert.True(ui.Press(NavAction.X));
        var options = Assert.IsType<CouchSheet>(ui.Frame.TopOverlay);
        Assert.Equal(["Play", "Details", FilmDetailsViewModel.ChooseVersionLabel, "Add to watchlist", "Mark as watched", MediaPage.IdentifyLabel], options.Rows.Select(r => r.Title));
        var choose = options.Rows.Single(r => r.Title == FilmDetailsViewModel.ChooseVersionLabel);
        Assert.Equal("3 versions", choose.Value);
        choose.Focus(Avalonia.Input.NavigationMethod.Directional);
        ui.Press(NavAction.Activate);
        Headless.Settle();
        var versions = Assert.IsType<CouchSheet>(ui.Frame.TopOverlay);
        // The best picture first (A plays it), then the rest; the edition from the folder's name.
        Assert.Equal(["4K · Dolby Vision", "1080p", "720p · Director's cut"], versions.Rows.Select(r => r.Title));
        Assert.All(versions.Rows, r => Assert.Matches(@"(GB|MB|KB)$", r.Value));

        // B closes the version sheet and nothing else: the grid, the same poster.
        ui.Press(NavAction.Back);
        Assert.False(ui.Frame.HasOverlay);
        Assert.Same(grid, ui.Frame.CurrentPage);
        Assert.Equal("Alien", ((CouchTile)ui.Focused!).Title);

        // Heat has one version: no Choose version.
        tiles[1].Focus(Avalonia.Input.NavigationMethod.Directional);
        ui.Press(NavAction.X);
        Assert.DoesNotContain(((CouchSheet)ui.Frame.TopOverlay!).Rows, r => r.Title == FilmDetailsViewModel.ChooseVersionLabel);
    });

    [Fact]
    public void The_film_page_offers_choose_version_after_the_play_choices() => Headless.Run(() =>
    {
        var shell = Shell();
        using var ui = new ShellUi();
        long id = shell.Library.Films().Single(f => f.Title == "Alien").Id;
        var page = (FilmDetailsPage)ui.Show(new FilmDetailsPage(shell, id), ShellRoutes.Media);
        ui.Press(NavAction.X);
        var options = Assert.IsType<CouchSheet>(ui.Frame.TopOverlay);
        Assert.Equal(FilmDetailsViewModel.ChooseVersionLabel, options.Rows[1].Title);
        Assert.True(options.Rows.Count <= Sheets.MaxRows);
        Assert.Same(page, ui.Frame.CurrentPage);
    });
}

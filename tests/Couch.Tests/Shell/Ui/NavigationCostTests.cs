using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Media.Data;
using Couch.Shell.Design.Controls;
using Couch.Shell.Design.Glass;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;
using Couch.Tests.Shell.Media;
using Xunit.Abstractions;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// What moving about costs, measured headless (the owner, 2026-11-15: "scrolling through the
/// films tab is laggy", "lags when trying to move around too fast"). Budgets are generous: they
/// catch work creeping back onto every move (tiles built again, pictures decoded again, cross-fade
/// layers piling up), not a machine being slow.
/// </summary>
// Alone, after the parallel tests: they assert on process-wide counters (ArtworkImages.LogoChecks,
// BlurCache.Shared.Made) that other UI tests running at the same moment could bump.
[Collection(Couch.Tests.Performance.PerformanceCollection.Name)]
public sealed class NavigationCostTests(ITestOutputHelper output)
{
    private static WriteableBitmap Art() => new(new PixelSize(64, 36), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    [Fact]
    public void Fifty_quick_moves_keep_the_shelf_to_three_layers_under_one_mask() => Headless.Run(() =>
    {
        var was = BlurCache.Shared;
        BlurCache.Shared = new BlurCache(null, _ => null); // nothing written to the real cache
        try
        {
            var shelf = new TopShelf { Ambient = true };
            Headless.Show(new Panel { Width = T.ReferenceWidth, Height = T.ReferenceHeight, Children = { shelf } });
            int most = 0, mostAmbient = 0;
            var clock = Couch.Tests.Performance.ThreadCpu.Start(); // the interface thread's CPU time: other load does not count
            for (int i = 0; i < 50; i++)
            {
                shelf.ArtworkPath = "art-" + i;
                shelf.Source = Art(); // a move every frame or so, far quicker than ArtworkChange
                Dispatcher.UIThread.RunJobs();
                most = Math.Max(most, shelf.LayerCount.Art);
                mostAmbient = Math.Max(mostAmbient, shelf.LayerCount.Ambient);
            }
            double perMove = clock.Elapsed.TotalMilliseconds / 50;
            Headless.Settle();
            output.WriteLine($"shelf: at most {most} art layers and {mostAmbient} ambient layers over 50 moves; {perMove:0.00} ms of UI-thread CPU per move");
            Assert.InRange(most, 1, TopShelf.MaxArtLayers);
            Assert.InRange(mostAmbient, 0, TopShelf.MaxArtLayers);
            var art = shelf.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_Art");
            Assert.NotNull(shelf.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_ArtClip").OpacityMask); // the one mask, on the clip ...
            Assert.Null(art.OpacityMask);
            Assert.All(art.Children, c => Assert.Null(c.OpacityMask)); // ... none per layer
            Assert.True(perMove < 16, $"{perMove:0.0} ms per move");
        }
        finally { BlurCache.Shared = was; }
    });

    /// <summary>A real 1 x 1 PNG, so the decoder has something to read.</summary>
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    [Fact]
    public void Holding_right_along_a_games_row_decodes_each_picture_once_and_judges_logos_off_the_interface_thread() => Headless.Run(() =>
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-navcost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var games = Enumerable.Range(1, 12).Select(i =>
            {
                string hero = Path.Combine(dir, $"hero-{i}.png"), logo = Path.Combine(dir, $"logo-{i}.png");
                File.WriteAllBytes(hero, Png);
                File.WriteAllBytes(logo, Png);
                return Couch.Tests.Shell.Games.GamesTestData.Steam($"{i}", $"Game {i:00}") with { Artwork = new Couch.Library.Games.GameArtwork(Hero: hero, Logo: logo) };
            }).ToArray();
            // No bound here: headless decodes every picture square (a hero at 3840 x 3840, 59 MB, not
            // 33), so 12 games would pass the default bound that real ones fit in. The bound has its
            // own tests (ShellBudgetTests, PictureMemoryTests).
            var images = new Couch.Shell.Pages.Games.ArtworkImages(memoryBytes: null);
            var ctx = new Couch.Shell.Pages.Games.GamesContext { Library = Couch.Tests.Shell.Games.GamesTestData.State(games), Images = images };
            var was = BlurCache.Shared;
            BlurCache.Shared = new BlurCache(null, _ => null);
            try
            {
                using var ui = new ShellUi();
                var page = new Couch.Shell.Pages.Home.HomePage(ctx);
                page.Shelf.Settle.Instant = true; // every move asks for its game's pictures: the worst case
                ui.Frame.Push(page);
                Headless.Settle();
                var uiChecksBefore = Couch.Shell.Pages.Games.ArtworkImages.LogoChecks.OnUiThread;
                ui.Press(NavAction.Down);
                void Moves(NavAction d)
                {
                    for (int i = 0; i < 11; i++)
                    {
                        ui.Router.Handle(d);
                        Dispatcher.UIThread.RunJobs();
                    }
                    // The pictures arrive from the workers.
                    for (int i = 0; i < 100 && images.Decoded > 0 && Couch.Shell.Pages.Games.ArtworkImages.LogoChecks.All == 0; i++) { Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
                    // Wait until the workers are done: the count must hold still for 300 ms (up to 5 s),
                    // or a decode still in flight would be counted against the next pass (a flake seen
                    // under a full parallel run).
                    int last = -1, still = 0;
                    for (int i = 0; i < 500 && still < 30; i++)
                    {
                        Thread.Sleep(10);
                        Dispatcher.UIThread.RunJobs();
                        if (images.Decoded == last) still++; else { still = 0; last = images.Decoded; }
                    }
                    Headless.Settle();
                }
                Moves(NavAction.Right);
                int there = images.Decoded;
                Moves(NavAction.Left);
                // Warm now (on the way out the art came too late to be blurred for most games;
                // on the way back each was blurred once): a third pass blurs and decodes nothing.
                int blursWarm = BlurCache.Shared.Made;
                Moves(NavAction.Right);
                output.WriteLine($"games row: {there} decodes going right over 12 games, {images.Decoded} after coming back; logo checks {Couch.Shell.Pages.Games.ArtworkImages.LogoChecks}; the cache keeps {images.BytesKept / 1048576.0:0} MB");
                // The shelf's hero and logo of each game, the tiles' own art, and (visual upgrade 2)
                // each tile's logo at tile size: each once.
                Assert.InRange(there, 1, 12 * 3 + 16);
                Assert.Equal(there, images.Decoded); // coming back decodes nothing again
                Assert.Equal(blursWarm, BlurCache.Shared.Made); // ... and once warm, a move blurs nothing
                Assert.Equal(uiChecksBefore, Couch.Shell.Pages.Games.ArtworkImages.LogoChecks.OnUiThread);
            }
            finally { BlurCache.Shared = was; }
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (IOException) { } }
    });

    [Fact]
    public void Moving_focus_fifty_times_in_a_200_film_grid_builds_no_tiles_and_decodes_each_poster_at_most_once() => Headless.Run(() =>
    {
        using var w = new MediaWorld();
        w.Add([.. Enumerable.Range(1, 200).Select(i => $@"Films\Film {i:000} ({1900 + i % 120})\Film {i:000} ({1900 + i % 120}).mkv")]);
        foreach (var f in w.Library.Films())
            w.Db.SetFilmDetails(f.Id, new MediaDetails(Poster: $"https://image.example/poster/{f.Id}.jpg", Fanart: $"https://image.example/fanart/{f.Id}.jpg"));
        var scan = new BackgroundMediaScan([MediaWorld.Root], (_, _) => Task.CompletedTask, a => a(), Serilog.Core.Logger.None);
        var artwork = new ArtworkLoader(Serilog.Core.Logger.None); // no network: every poster "fails" at once, but each decode is counted
        var shell = new MediaShell(w.Db, scan, new FakePlayerFactory(), artwork, Serilog.Core.Logger.None);
        using var ui = new ShellUi();
        var page = ui.Show(new MediaGridPage(shell, MediaGridKind.Films));
        var tiles = page.GetVisualDescendants().OfType<CouchMediaTile>().ToList();
        Assert.Equal(45, tiles.Count); // two rows on screen, three under them
        int decodesAtStart = artwork.Decodes;

        var clock = Couch.Tests.Performance.ThreadCpu.Start(); // the interface thread's CPU time: other load does not count
        for (int i = 0; i < 25; i++) ui.Press(NavAction.Right);
        for (int i = 0; i < 25; i++) ui.Press(i % 2 == 0 ? NavAction.Down : NavAction.Left);
        double perMove = clock.Elapsed.TotalMilliseconds / 50;

        var after = page.GetVisualDescendants().OfType<CouchMediaTile>().ToList();
        output.WriteLine($"grid: {tiles.Count} tiles before, {after.Count} after; {decodesAtStart} decodes at open, {artwork.Decodes} after 50 moves; {perMove:0.0} ms of UI-thread CPU per move (headless, with layout)");
        Assert.Subset(after.ToHashSet(), tiles.ToHashSet()); // the same controls, used again ...
        Assert.InRange(after.Count, 45, 13 * 9); // ... and a few rows more, however long the list
        Assert.True(artwork.Decodes <= 200, $"{artwork.Decodes} decodes for 200 posters");
        Assert.True(decodesAtStart < 200, "posters far from the screen are not decoded at open");
        Assert.True(perMove < 250, $"{perMove:0} ms per move");
    });
}

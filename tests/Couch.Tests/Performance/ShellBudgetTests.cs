using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Couch.Core.Design;
using Couch.Core.Settings;
using Couch.Shell.Design.Glass;
using Couch.Shell.Pages.Games;
using Couch.Tests.Shell.Ui;
using Xunit.Abstractions;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Performance;

/// <summary>
/// Performance budgets (A-16), headless, so the fixes in LESSONS.md cannot quietly come undone:
/// the graphics card's picture memory, bounded caches, and the cost of building a big grid.
/// Budgets are about 3x what was measured on the desk PC (written beside each), so they catch
/// work creeping back, not a slow machine. Each move's decodes, blurs and shelf layers are in
/// Shell/Ui/NavigationCostTests.cs.
/// </summary>
[Collection(PerformanceCollection.Name)]
public sealed class ShellBudgetTests(ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;

    private static Type ShellProgram => typeof(Couch.Shell.App).Assembly.GetType("Couch.Shell.Program", throwOnError: true)!;

    [Fact]
    public void The_default_picture_memory_on_the_graphics_card_is_512_MB()
    {
        // LESSONS.md: Avalonia's 28 MB default made the shelf's 4K art upload again every frame.
        Assert.Equal(512, TestPc.Settings.ShellGpuPictureMemoryMb);
        Assert.Equal(512L * 1024 * 1024, RenderBudget.BytesFor(TestPc.Settings.ShellGpuPictureMemoryMb));
    }

    [Fact]
    public void The_graphics_card_is_woken_early_by_default_and_the_switch_is_read_at_start()
    {
        // docs/overnight-2026-12-08/speed.md: the driver's first device took ~300 ms of the interface thread.
        Assert.True(TestPc.Settings.ShellWarmGpuAtStart);
        Assert.True(SettingsCatalog.Get(nameof(CouchSettings.ShellWarmGpuAtStart))!.Info.RequiresRestart);
        // The start reads settings.json once for the renderer and the warm-up (Program.StartSettings).
        var first = ShellProgram.GetMethod("StartSettings", Hidden)!.Invoke(null, null);
        Assert.Same(first, ShellProgram.GetMethod("StartSettings", Hidden)!.Invoke(null, null));
    }

    [Fact]
    public void The_shell_hands_the_picture_memory_setting_to_Avalonia()
    {
        var skia = (SkiaOptions)ShellProgram.GetField("Skia", Hidden)!.GetValue(null)!;
        int setting = (int)ShellProgram.GetMethod("PictureMemorySetting", Hidden)!.Invoke(null, null)!;
        // What settings.json says (read only), in bytes; 0 means Avalonia's own default.
        Assert.Equal(RenderBudget.BytesFor(setting) ?? RenderBudget.AvaloniaDefaultBytes, skia.MaxGpuResourceSizeBytes);

        // And the program's AppBuilder registers exactly those options (AppBuilder.With(Skia)):
        // building it runs nothing; its option initializers are what Avalonia binds at start.
        var builder = (AppBuilder)ShellProgram.GetMethod("BuildAvaloniaApp", Hidden)!.Invoke(null, null)!;
        var registered = RegisteredOptions(builder);
        output.WriteLine("options registered by BuildAvaloniaApp: " + string.Join(", ", registered.Select(o => o.GetType().Name)));
        Assert.Contains(registered, o => ReferenceEquals(o, skia));
    }

    /// <summary>The option objects an AppBuilder's With(...) calls captured (closures over the options).</summary>
    private static List<object> RegisteredOptions(AppBuilder builder)
    {
        var found = new List<object>();
        foreach (var field in typeof(AppBuilder).GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (field.GetValue(builder) is not Delegate d) continue;
            foreach (var one in d.GetInvocationList())
            {
                if (one.Target is null) continue;
                foreach (var captured in one.Target.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    if (captured.GetValue(one.Target) is { } value && value is not AppBuilder) found.Add(value);
            }
        }
        return found;
    }

    [Fact]
    public void The_blur_cache_keeps_at_most_32_pictures_in_memory_after_a_long_walk() => Headless.Run(() =>
    {
        var cache = new BlurCache(null, _ => null);
        var art = new WriteableBitmap(new PixelSize(64, 36), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        for (int i = 0; i < 200; i++)
            cache.FromBitmap("art-" + i, art, 1920, 1080, new DesignRect(0, 0, 1920, 1080)).Wait();
        int inMemory = MemoryEntries(cache);
        output.WriteLine($"blur cache: {inMemory} in memory after 200 different pictures (bound {BlurCache.MemoryEntries})");
        Assert.InRange(inMemory, 1, 32); // the budget, not the constant: raising the bound should be a decision
    });

    private static int MemoryEntries(BlurCache cache)
    {
        var memory = typeof(BlurCache).GetField("_memory", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(cache)!;
        return (int)memory.GetType().GetProperty("Count")!.GetValue(memory)!;
    }

    /// <summary>A real 1 x 1 PNG; decoded to a tile's width it is a full-size picture (560 px wide at 4K; headless decodes it square).</summary>
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    [Fact]
    public void The_games_picture_cache_keeps_to_its_bound_over_a_long_walk_and_the_newest_stay_decoded() => Headless.Run(() =>
    {
        // The earlier finding: ArtworkImages kept every picture it decoded.
        // 300 different covers at the TV's width are about 370 MB here (headless decodes them
        // 560 x 560; real ones are 560 x 840, 560 MB); with a 64 MB bound the cache keeps 64 MB
        // at most, the most recent ones, and those are not decoded again.
        string dir = Path.Combine(Path.GetTempPath(), "couch-artbound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var files = Enumerable.Range(0, 300).Select(i => Path.Combine(dir, $"cover-{i}.png")).ToArray();
            foreach (var f in files) File.WriteAllBytes(f, Png);
            var images = new ArtworkImages(64L * 1024 * 1024);
            foreach (var f in files) images.Load(f, Couch.Core.Design.DesignTokens.Size.TileWidth).Wait();
            // The cache takes each picture in once its decode has finished.
            Assert.True(SpinWait.SpinUntil(() => images.Counts.Kept + images.Counts.LetGo >= files.Length, TimeSpan.FromSeconds(30)));
            var one = images.Load(files[^1], Couch.Core.Design.DesignTokens.Size.TileWidth).Result!;
            long bytes = images.BytesKept;
            output.WriteLine($"300 covers decoded at {one.PixelSize.Width} x {one.PixelSize.Height}: the cache keeps {images.Counts.Kept} ({bytes / 1048576.0:0.0} MB, bound 64 MB), let go of {images.Counts.LetGo}");
            Assert.Equal(ArtworkImages.PixelsFor(Couch.Core.Design.DesignTokens.Size.TileWidth), one.PixelSize.Width);
            Assert.InRange(bytes, 1, 64L * 1024 * 1024);
            Assert.True(images.Counts.LetGo > 200, $"only {images.Counts.LetGo} let go");
            int decoded = images.Decoded;
            for (int i = 1; i <= 10; i++) images.Load(files[^i], Couch.Core.Design.DesignTokens.Size.TileWidth).Wait();
            Assert.Equal(decoded, images.Decoded); // the most recent are still there
            images.Load(files[0], Couch.Core.Design.DesignTokens.Size.TileWidth).Wait();
            Assert.Equal(decoded + 1, images.Decoded); // the oldest was let go, and comes back by decoding again
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (IOException) { } }
    });

    [Fact]
    public void The_shell_bounds_its_picture_caches_with_the_setting()
    {
        Assert.Equal(512L * 1024 * 1024, ArtworkImages.From(TestPc.Settings).MemoryBound);
        Assert.Equal(128L * 1024 * 1024, ArtworkImages.From(TestPc.After(new CouchSettings { ShellArtworkMemoryMb = 128 })).MemoryBound);
        Assert.Null(ArtworkImages.From(TestPc.After(new CouchSettings { ShellArtworkMemoryMb = 0 })).MemoryBound); // the switch: no bound, as before
    }

    [Fact]
    public void Building_the_games_grid_of_2000_tiles_stays_within_budget() => Headless.Run(() =>
    {
        // Measured on the desk PC, headless Debug, 2026-11-16: 3.1 s to build and lay out 2,000
        // tiles, 71 ms per move (with headless layout and 90 render ticks per press), the grid
        // holding 223 MB of managed memory, and the walk adding nothing. Budgets are about 3x.
        // The grids build every tile; building them twice, or per move, or a
        // walk that keeps what it passed, blows through these.
        var ctx = new GamesContext
        {
            Library = State(Enumerable.Range(1, 2000).Select(i => Steam(i.ToString("0000"), $"Game {i:0000}")).ToArray()),
        };
        long before = GC.GetTotalMemory(forceFullCollection: true);
        using var ui = new ShellUi();
        // The interface thread's CPU time (ThreadCpu), not a stopwatch: other programs taking the
        // processor away (a build at the desk) must not push a budget over.
        var clock = ThreadCpu.Start();
        var page = ui.Show(new GameGridPage(ctx), Couch.Shell.Host.ShellRoutes.GameGrid);
        double buildMs = clock.Elapsed.TotalMilliseconds;
        var tiles = page.GetVisualDescendants().OfType<Couch.Shell.Design.Controls.CouchTile>().ToList();
        long built = GC.GetTotalMemory(forceFullCollection: true);

        // A walk down the grid and back, then the memory it kept.
        clock.Restart();
        for (int i = 0; i < 40; i++) ui.Press(Couch.Shell.Input.NavAction.Down);
        for (int i = 0; i < 40; i++) ui.Press(Couch.Shell.Input.NavAction.Up);
        double perMove = clock.Elapsed.TotalMilliseconds / 80;
        Headless.Settle();
        long walked = GC.GetTotalMemory(forceFullCollection: true);
        var after = page.GetVisualDescendants().OfType<Couch.Shell.Design.Controls.CouchTile>().ToList();
        double gridMb = (built - before) / 1048576.0, walkMb = (walked - built) / 1048576.0;
        output.WriteLine($"games grid: {tiles.Count} tiles built in {buildMs:0} ms of interface-thread CPU, holding {gridMb:0} MB; {perMove:0.0} ms per move over 80 moves; the walk added {walkMb:0.0} MB");
        Assert.Equal(2000, tiles.Count);
        Assert.Equal(tiles, after); // the walk built no tile again
        Assert.True(buildMs < 10_000, $"building 2,000 tiles took {buildMs:0} ms (budget 10,000)");
        Assert.True(perMove < 220, $"{perMove:0.0} ms per move (budget 220)");
        Assert.True(gridMb < 700, $"the grid holds {gridMb:0} MB (budget 700)");
        Assert.True(walkMb < 50, $"a walk down and back kept {walkMb:0.0} MB more (budget 50)");
    });
}

using Couch.Core.Design;
using Couch.Shell.Design.Glass;
using SkiaSharp;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

public class BlurPlanTests
{
    [Fact]
    public void Art_fills_its_frame_centred_with_its_shape_kept()
    {
        var frame = new DesignRect(0, 0, 1920, 620);
        var hero = BlurPlan.UniformToFill(3840, 1240, frame); // a Steam hero fits exactly
        Assert.Equal(new DesignRect(0, 0, 1920, 620), hero);
        var wide = BlurPlan.UniformToFill(1920, 1080, frame); // 16:9 is cropped top and bottom
        Assert.Equal(1920, wide.Width, 6);
        Assert.Equal(1080, wide.Height, 6);
        Assert.Equal(-230, wide.Y, 6);
        var tall = BlurPlan.UniformToFill(600, 900, frame); // a cover is cropped heavily, centred
        Assert.Equal(1920, tall.Width, 6);
        Assert.Equal((620 - tall.Height) / 2, tall.Y, 6);
    }

    [Fact]
    public void The_cache_key_changes_with_the_art_and_the_layout_but_not_otherwise()
    {
        var frame = new DesignRect(0, 0, 1920, 620);
        string a = BlurPlan.Key(@"C:\art\hero.jpg", 100, 5, 1920, 1080, frame);
        Assert.Equal(a, BlurPlan.Key(@"c:\ART\hero.jpg", 100, 5, 1920, 1080, frame));
        Assert.NotEqual(a, BlurPlan.Key(@"C:\art\hero.jpg", 101, 5, 1920, 1080, frame));
        Assert.NotEqual(a, BlurPlan.Key(@"C:\art\hero.jpg", 100, 6, 1920, 1080, frame));
        Assert.NotEqual(a, BlurPlan.Key(@"C:\art\hero.jpg", 100, 5, 1920, 1080, frame with { Height = 600 }));
        Assert.Matches("^[0-9a-f]{32}$", a);
    }

    [Fact]
    public void Blurred_art_is_small_and_its_blur_is_scaled_with_it()
    {
        Assert.Equal((480, 270), BlurPlan.OutputSize(1920, 1080));
        Assert.Equal(T.Material.FrostBlur * T.Material.FrostScale, BlurPlan.Sigma);
    }

    [Fact]
    public void The_saturation_matrix_keeps_grey_grey()
    {
        var m = BlurPlan.SaturationMatrix();
        for (int row = 0; row < 3; row++)
            Assert.Equal(1.0, m[row * 5] + m[row * 5 + 1] + m[row * 5 + 2], 5);
    }
}

public class FrostRendererTests
{
    private static SKBitmap Solid(SKColor colour, int w, int h)
    {
        var b = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        b.Erase(colour);
        return b;
    }

    [Fact]
    public void White_art_comes_out_no_brighter_than_the_frost_brightness()
    {
        using var art = Solid(SKColors.White, 400, 200);
        using var frosted = FrostRenderer.Render(art, 1920, 1080, new DesignRect(0, 0, 1920, 620));
        using var pixels = SKBitmap.FromImage(frosted);
        Assert.Equal(480, pixels.Width);
        Assert.Equal(270, pixels.Height);
        int max = 0;
        for (int y = 0; y < pixels.Height; y += 7)
            for (int x = 0; x < pixels.Width; x += 7)
            {
                var c = pixels.GetPixel(x, y);
                max = Math.Max(max, Math.Max(c.Red, Math.Max(c.Green, c.Blue)));
                Assert.Equal(255, c.Alpha);
            }
        Assert.InRange(max, T.Material.BrightestFrost.R - 3, T.Material.BrightestFrost.R + 1);
    }

    [Fact]
    public void Saturated_art_never_goes_past_the_ceiling_either()
    {
        using var art = Solid(new SKColor(255, 30, 30), 200, 200);
        using var frosted = FrostRenderer.Render(art, 1920, 1080, new DesignRect(0, 0, 1920, 620));
        using var pixels = SKBitmap.FromImage(frosted);
        var c = pixels.GetPixel(240, 100);
        Assert.True(c.Red <= Math.Ceiling(255 * T.Material.FrostBrightness) + 1);
        Assert.True(c.Red > c.Green * 2, "the colour is kept");
    }

    [Fact]
    public void Below_the_frame_the_art_continues_instead_of_going_black()
    {
        using var art = Solid(new SKColor(200, 200, 200), 400, 200);
        using var frosted = FrostRenderer.Render(art, 1920, 1080, new DesignRect(0, 0, 1920, 620));
        using var pixels = SKBitmap.FromImage(frosted);
        var below = pixels.GetPixel(240, 260);
        Assert.True(below.Red > 40, $"bottom of the page is {below}");
    }

    [Fact]
    public async Task The_cache_makes_a_file_once_and_reads_it_back()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-blur-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            string png = Path.Combine(dir, "art.png");
            Directory.CreateDirectory(dir);
            using (var art = Solid(SKColors.SteelBlue, 64, 32))
            using (var data = art.Encode(SKEncodedImageFormat.Png, 100))
                File.WriteAllBytes(png, data.ToArray());
            var frame = new DesignRect(0, 0, 1920, 620);
            string cacheDir = Path.Combine(dir, "blur");
            // No Avalonia renderer in tests: the PNG bytes are checked instead of a bitmap.
            int decoded = 0;
            Avalonia.Media.Imaging.Bitmap? Decode(Stream s)
            {
                using var check = SKBitmap.Decode(s);
                if (check is { Width: 480, Height: 270 }) decoded++;
                return null;
            }
            var first = new BlurCache(cacheDir, Decode);
            var task = first.FromFile(png, 1920, 1080, frame);
            await task;
            Assert.Equal(1, first.Made);
            Assert.Equal(1, decoded);
            Assert.Single(Directory.GetFiles(cacheDir, "*.png"));
            Assert.Same(task, first.FromFile(png, 1920, 1080, frame)); // from memory
            var second = new BlurCache(cacheDir, Decode);
            await second.FromFile(png, 1920, 1080, frame);
            Assert.Equal(0, second.Made);
            Assert.Equal(1, second.FromDisk);
            Assert.Equal(2, decoded);
            Assert.Null(await second.FromFile(Path.Combine(dir, "missing.png"), 1920, 1080, frame));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// The lag on the Films tab (2026-11-15): every focus move on a film with TMDB art encoded the
    /// 4K backdrop to a PNG on the interface thread before even looking in the cache.
    /// </summary>
    [Fact]
    public async Task Art_in_memory_is_copied_off_the_callers_thread_once_and_never_again_from_the_cache()
    {
        var cache = new BlurCache(null, _ => null);
        int caller = Environment.CurrentManagedThreadId;
        int copiedOn = caller;
        SKBitmap Copy()
        {
            copiedOn = Environment.CurrentManagedThreadId;
            return Solid(SKColors.SteelBlue, 64, 36);
        }
        var frame = new DesignRect(0, 0, 1920, 620);
        var clock = Couch.Tests.Performance.ThreadCpu.Start(); // this thread's CPU time: other load does not count
        var first = cache.FromSource("https://image.tmdb.org/t/p/original/a.jpg", 3840, 2160, Copy, 1920, 1080, frame);
        // Fifty moves back and forth over the same film: the same task, nothing copied again.
        for (int i = 0; i < 50; i++) Assert.Same(first, cache.FromSource("https://image.tmdb.org/t/p/original/a.jpg", 3840, 2160, Copy, 1920, 1080, frame));
        double callerMs = clock.Elapsed.TotalMilliseconds;
        await first;
        Assert.Equal(1, cache.Copies);
        Assert.Equal(1, cache.Made);
        Assert.NotEqual(caller, copiedOn);
        // The caller's 51 calls are only key look-ups (a generous budget in CPU time; they take well under a millisecond each,
        // and copying 4K art on this thread would take far more).
        Assert.True(callerMs < 250, $"{callerMs:0} ms on the caller's thread");
    }
}

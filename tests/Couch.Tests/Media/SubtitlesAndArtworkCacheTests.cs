using Couch.Core.Design;
using Couch.Media.Metadata;
using Couch.Media.Playback.Mpv;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

public class SubtitleStyleTests
{
    private static Dictionary<string, string> Options(MpvPlayerOptions o) => o.ToMpvOptions().ToDictionary(x => x.Name, x => x.Value);

    [Fact]
    public void Compiled_shaders_are_kept_between_starts_when_a_folder_is_given()
    {
        // The first film after a shell start spent 2.2 s compiling shaders (TV checks, 2026-11-19).
        var o = Options(new MpvPlayerOptions { ShaderCacheDirectory = @"C:\Maru\cache\mpv-shaders" });
        Assert.Equal("yes", o["gpu-shader-cache"]);
        Assert.Equal(@"C:\Maru\cache\mpv-shaders", o["gpu-shader-cache-dir"]);
        Assert.True(MpvPlayer.IsOptional("gpu-shader-cache-dir")); // an older mpv still plays
        Assert.DoesNotContain("gpu-shader-cache-dir", Options(new MpvPlayerOptions()).Keys);
    }

    [Fact]
    public void Subtitles_use_the_design_systems_font_colours_and_safe_area()
    {
        var o = Options(new MpvPlayerOptions { SubtitleFontsDirectory = @"C:\Couch\cache\fonts" });
        Assert.Equal("Inter", o["sub-font"]);
        Assert.Equal(DesignTokens.Subtitles.FontFamily, o["sub-font"]);
        Assert.Equal("36", o["sub-font-size"]); // 54 design px at 1080 = 36 of mpv's 720-line units
        Assert.Equal(DesignTokens.Colors.TextPrimary.Hex, o["sub-color"]);
        Assert.Equal("#CC000000", o["sub-outline-color"]);
        Assert.Equal("2", o["sub-outline-size"]);
        Assert.Equal(DesignTokens.Colors.Shadow.Hex, o["sub-shadow-color"]);
        Assert.Equal("40", o["sub-margin-y"]); // the safe area's 60 px
        Assert.Equal(@"C:\Couch\cache\fonts", o["sub-fonts-dir"]);
    }

    [Theory]
    [InlineData("small", "29.3")]
    [InlineData("medium", "36")]
    [InlineData("large", "44")]
    [InlineData("LARGE", "44")]
    [InlineData("huge", "36")] // unknown: medium
    public void The_SubtitleSize_setting_picks_a_design_size(string setting, string mpv)
    {
        Assert.Equal(mpv, Options(new MpvPlayerOptions { SubtitleSize = setting })["sub-font-size"]);
    }

    [Fact]
    public void Styling_is_a_switch_and_older_mpv_names_are_known()
    {
        Assert.DoesNotContain(Options(new MpvPlayerOptions { StyleSubtitles = false }).Keys, k => k.StartsWith("sub-font"));
        Assert.Equal("sub-border-color", MpvPlayerOptions.OlderName("sub-outline-color"));
        Assert.Equal("sub-border-size", MpvPlayerOptions.OlderName("sub-outline-size"));
        Assert.Null(MpvPlayerOptions.OlderName("sub-font"));
    }

    [Fact]
    public void Every_size_is_at_least_the_type_floor_and_they_grow()
    {
        var sizes = DesignTokens.Subtitles.Sizes.Select(s => s.Size).ToList();
        Assert.True(sizes[0] >= DesignTokens.Type.Floor);
        Assert.Equal(sizes.Order(), sizes);
        Assert.Equal(["small", "medium", "large"], DesignTokens.Subtitles.Sizes.Select(s => s.Name));
        var setting = Couch.Core.Settings.SettingsCatalog.Get("SubtitleSize");
        Assert.Equal(DesignTokens.Subtitles.Sizes.Select(s => s.Name), setting.Choices.Select(c => c.Value));
    }
}

public sealed class TmdbArtworkCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];
    private DateTime _now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private TmdbArtworkCache Cache(long max = 1000) => new(_dir, ListSink.Logger(_log), max, () => _now);

    private static string Url(int n) => TmdbClient.ImageBase + $"w500/poster{n}.jpg";

    [Fact]
    public void An_image_is_kept_and_read_back()
    {
        var cache = Cache();
        Assert.Null(cache.TryGet(Url(1)));
        cache.Put(Url(1), [1, 2, 3]);
        Assert.Equal([1, 2, 3], Cache().TryGet(Url(1)));
        Assert.EndsWith(".jpg", cache.PathFor(Url(1)));
    }

    [Fact]
    public void Only_TMDB_images_are_kept_never_local_artwork_or_other_sites()
    {
        var cache = Cache();
        cache.Put(@"D:\movies\Alien (1979)\poster.jpg", [1]);
        cache.Put("https://example.com/poster.jpg", [1]);
        Assert.False(Directory.Exists(_dir));
        Assert.False(TmdbArtworkCache.IsCacheable(@"D:\movies\Alien (1979)\poster.jpg"));
        Assert.True(TmdbArtworkCache.IsCacheable(Url(1)));
    }

    [Fact]
    public void Over_the_cap_the_images_used_longest_ago_go_first()
    {
        var cache = Cache(max: 1000);
        for (int i = 1; i <= 3; i++)
        {
            cache.Put(Url(i), new byte[400]);
            _now = _now.AddMinutes(1);
        }
        // 3 x 400 > 1000: poster 1 (oldest) went when poster 3 came.
        Assert.Null(cache.TryGet(Url(1)));
        Assert.NotNull(cache.TryGet(Url(2))); // reading it makes it recent
        _now = _now.AddMinutes(1);
        cache.Put(Url(4), new byte[400]);
        Assert.NotNull(cache.TryGet(Url(2)));
        Assert.Null(cache.TryGet(Url(3)));
        Assert.True(cache.SizeBytes <= 1000);
        Assert.Contains(_log, l => l.Contains("removed 1 image(s)"));
    }

    [Fact]
    public void An_image_bigger_than_the_whole_cap_is_not_kept()
    {
        var cache = Cache(max: 100);
        cache.Put(Url(1), new byte[101]);
        Assert.Null(cache.TryGet(Url(1)));
    }
}

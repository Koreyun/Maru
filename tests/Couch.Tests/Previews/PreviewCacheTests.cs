using Couch.Core.Previews;
using Couch.Library.Metadata;

namespace Couch.Tests.Previews;

/// <summary>
/// The downloaded preview trailers keep to their budget (setting PreviewCacheMb): the ones shown
/// longest ago go first, the one playing never does, half downloads are cleared; and the Steam
/// store's answer gives the smallest file of the highlighted trailer.
/// </summary>
public sealed class PreviewCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maru-preview-tests-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 11, 17, 3, 0, 0, DateTimeKind.Utc);

    public PreviewCacheTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Put(PreviewCache cache, string key, int bytes, DateTime shown)
    {
        string p = cache.PathFor(key, ".webm");
        File.WriteAllBytes(p, new byte[bytes]);
        File.SetLastWriteTimeUtc(p, shown);
        return p;
    }

    [Fact]
    public void Over_budget_the_least_recently_shown_go_first()
    {
        var cache = new PreviewCache(_dir, budgetBytes: 2500, () => _now);
        string a = Put(cache, "steam:1", 1000, _now.AddHours(-3));
        string b = Put(cache, "steam:2", 1000, _now.AddHours(-2));
        string c = Put(cache, "steam:3", 1000, _now.AddHours(-1));
        Assert.Equal(3000, cache.TotalBytes);
        var removed = cache.Trim();
        Assert.Equal([a], removed);
        Assert.True(File.Exists(b) && File.Exists(c));
        Assert.True(cache.TotalBytes <= cache.BudgetBytes);
    }

    [Fact]
    public void Showing_one_keeps_it()
    {
        var cache = new PreviewCache(_dir, budgetBytes: 2500, () => _now);
        string a = Put(cache, "steam:1", 1000, _now.AddHours(-3));
        string b = Put(cache, "steam:2", 1000, _now.AddHours(-2));
        Put(cache, "steam:3", 1000, _now.AddHours(-1));
        cache.Touch(a);
        Assert.Equal([b], cache.Trim());
        Assert.Equal(a, cache.Find("steam:1"));
    }

    [Fact]
    public void The_one_playing_is_never_removed()
    {
        var cache = new PreviewCache(_dir, budgetBytes: 500, () => _now);
        string a = Put(cache, "steam:1", 1000, _now.AddHours(-3));
        string b = Put(cache, "steam:2", 1000, _now.AddHours(-2));
        var removed = cache.Trim(keep: a);
        Assert.Equal([b], removed);
        Assert.True(File.Exists(a));
        Assert.False(cache.Fits(501));
        Assert.True(cache.Fits(500));
    }

    [Fact]
    public void Old_half_downloads_are_cleared_and_never_count()
    {
        var cache = new PreviewCache(_dir, budgetBytes: 10_000, () => _now);
        string part = cache.PathFor("steam:9", ".webm") + PreviewCache.PartSuffix;
        File.WriteAllBytes(part, new byte[5000]);
        File.SetLastWriteTimeUtc(part, _now.AddHours(-1));
        string fresh = cache.PathFor("steam:8", ".webm") + PreviewCache.PartSuffix;
        File.WriteAllBytes(fresh, new byte[5000]);
        File.SetLastWriteTimeUtc(fresh, _now);
        Assert.Equal(0, cache.TotalBytes);
        Assert.Null(cache.Find("steam:9"));
        Assert.Equal([part], cache.Trim());
        Assert.True(File.Exists(fresh), "a download in progress is left alone");
    }

    [Theory]
    [InlineData("steam:1145360", ".webm", "steam-1145360.webm")]
    [InlineData("film:42", "mp4", "film-42.mp4")]
    [InlineData("..\\..\\windows", ".webm", "windows.webm")]
    [InlineData("steam:1", ".exe", "steam-1.bin")]
    public void Only_safe_names_reach_the_disk(string key, string ext, string name) =>
        Assert.Equal(Path.Combine(_dir, name), new PreviewCache(_dir, 1).PathFor(key, ext));

    private const string Answer = """
    {"1145360":{"success":true,"data":{"name":"Hades","movies":[
      {"id":1,"name":"Launch trailer","highlight":false,"webm":{"480":"https://video.akamai.steamstatic.com/a/1/movie480.webm","max":"https://video.akamai.steamstatic.com/a/1/movie_max.webm"}},
      {"id":2,"name":"Micro","highlight":true,"mp4":{"480":"http://cdn.akamai.steamstatic.com/a/2/movie480.mp4","max":"https://cdn.akamai.steamstatic.com/a/2/movie_max.mp4"},
                                              "webm":{"max":"https://cdn.akamai.steamstatic.com/a/2/movie_max.webm"}},
      {"id":3,"name":"Stream only","highlight":false,"hls_h264":"https://video.akamai.steamstatic.com/a/3/hls.m3u8"},
      {"id":4,"name":"Elsewhere","highlight":false,"webm":{"480":"https://evil.example/x.webm"}}
    ]}}}
    """;

    [Fact]
    public void The_highlighted_trailers_smallest_file_is_picked()
    {
        var files = SteamTrailers.Parse("1145360", Answer);
        Assert.Equal(5, files.Count); // movie 1: two webm; movie 2: mp4 480, webm max, mp4 max; no stream, nothing from elsewhere
        var pick = SteamTrailers.Smallest(files)!;
        Assert.Equal(2, pick.MovieId);
        Assert.Equal(("mp4", "480"), (pick.Container, pick.Quality));
        Assert.Equal("https://cdn.akamai.steamstatic.com/a/2/movie480.mp4", pick.Url); // always https
        Assert.DoesNotContain(files, f => f.Url.Contains("evil"));
    }

    [Fact]
    public void Without_a_highlight_the_first_trailers_webm_480_wins()
    {
        var pick = SteamTrailers.Smallest(SteamTrailers.Parse("1145360", Answer.Replace("\"highlight\":true", "\"highlight\":false")))!;
        Assert.Equal(1, pick.MovieId);
        Assert.Equal(("webm", "480"), (pick.Container, pick.Quality));
    }

    [Fact]
    public void No_trailers_or_another_apps_answer_give_nothing()
    {
        Assert.Empty(SteamTrailers.Parse("1", Answer));
        Assert.Empty(SteamTrailers.Parse("1145360", """{"1145360":{"success":true,"data":{"name":"x"}}}"""));
        Assert.Empty(SteamTrailers.Parse("1145360", "not json"));
        Assert.Null(SteamTrailers.Smallest([]));
    }
}

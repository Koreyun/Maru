using Couch.Library.Metadata;

namespace Couch.Tests.Library;

public class SteamNewsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maru-news-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (DirectoryNotFoundException) { } }

    // Shaped like Steam's answer (ISteamNews/GetNewsForApp/v2): two of the game's own posts, one
    // press article from another site, out of date order.
    private const string Answer = """
    {"appnews":{"appid":1145360,"newsitems":[
      {"gid":"1","title":"Patch 1.2 &amp; balance","url":"https://store.steampowered.com/news/1","feedlabel":"Community Announcements","date":1763500000,"feed_type":1,"appid":1145360,
       "contents":"[img]{STEAM_CLAN_IMAGE}/1/abc.png[/img][h2]Fixes[/h2][list][*]Boss no longer gets stuck[*]Faster loading[/list] See https://example.com for more...","tags":["patchnotes"]},
      {"gid":"2","title":"A review elsewhere","url":"https://press.example/2","feedlabel":"PC Gamer","date":1763600000,"feed_type":0,"appid":1145360,"contents":"Press words"},
      {"gid":"3","title":"Winter sale","url":"https://store.steampowered.com/news/3","feedlabel":"Community Announcements","date":1763700000,"feed_type":1,"appid":1145360,"contents":"<p>Up to <b>50%</b> off.</p>"}
    ]}}
    """;

    [Fact]
    public void Only_the_games_own_posts_newest_first_as_plain_words()
    {
        var items = SteamNewsClient.Parse("1145360", Answer);
        Assert.Equal(["Winter sale", "Patch 1.2 & balance"], items.Select(i => i.Title));
        Assert.Equal("Up to 50% off.", items[0].Excerpt);
        Assert.False(items[0].PatchNotes);
        Assert.True(items[1].PatchNotes);
        Assert.Equal("Fixes Boss no longer gets stuck Faster loading See for more…", items[1].Excerpt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1763700000).UtcDateTime, items[0].DateUtc);
    }

    [Fact]
    public void Long_posts_are_cut_at_a_word()
    {
        string e = SteamNewsClient.Excerpt(string.Join(' ', Enumerable.Repeat("words", 100)));
        Assert.True(e.Length <= SteamNewsClient.ExcerptLength + 1);
        Assert.EndsWith("words…", e);
    }

    [Fact]
    public async Task It_asks_once_then_answers_from_disk_and_a_failure_shows_nothing()
    {
        var http = new RecordedHttp().On("GetNewsForApp", Answer);
        var client = new SteamNewsClient(new HttpClient(http), new SteamStoreCache(_dir) { MaxAge = SteamNewsClient.Fresh }, Serilog.Core.Logger.None);
        Assert.Equal(2, (await client.LatestAsync("1145360")).Count);
        Assert.Equal(2, (await client.LatestAsync("1145360")).Count);
        Assert.Single(http.Requests);
        Assert.DoesNotContain("key=", http.Requests[0].RequestUri!.ToString()); // keyless

        var down = new SteamNewsClient(new HttpClient(new RecordedHttp()), new SteamStoreCache(_dir + "-2"), Serilog.Core.Logger.None);
        Assert.Empty(await down.LatestAsync("1145360")); // Steam said 404
        Assert.Empty(await client.LatestAsync("not-a-number"));
    }
}

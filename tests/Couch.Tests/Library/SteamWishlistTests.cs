using System.Net;
using Couch.Core.Browse;
using Couch.Library.Import;
using Couch.Tests.Fakes;

namespace Couch.Tests.Library;

/// <summary>
/// "Out this week" from the Steam wishlist: the keyless
/// wishlist and store reads (recorded answers, never the network), the pick, and the copy kept on
/// the PC.
/// </summary>
public sealed class SteamWishlistTests
{
    private const string Id = "76561198000000001";

    // Shaped like Steam's real answers (2026-11-20): one game with a full date, one with only a year.
    private const string Wishlist = """{"response":{"items":[{"appid":3161310,"priority":0,"date_added":1795143503},{"appid":1757350,"priority":0,"date_added":1795143396}]}}""";
    private const string Items = """
        {"response":{"store_items":[
          {"item_type":0,"id":3161310,"success":1,"visible":true,"name":"Hela: of Mice & Magic","appid":3161310,
           "assets":{"asset_url_format":"steam/apps/3161310/${FILENAME}?t=1","library_capsule":"abc/library_600x900.jpg","main_capsule":"abc/capsule_616x353.jpg","header":"abc/header.jpg"},
           "release":{"steam_release_date":1796119200,"is_coming_soon":true,"coming_soon_display":"date_full"},"is_coming_soon":true},
          {"item_type":0,"id":1757350,"success":1,"visible":true,"name":"ILL","appid":1757350,
           "release":{"steam_release_date":1830240000,"is_coming_soon":true,"coming_soon_display":"date_year"},"is_coming_soon":true},
          {"item_type":0,"id":999,"success":2}
        ]}}
        """;

    [Fact]
    public async Task The_wishlist_and_its_release_dates_are_read_without_a_key()
    {
        var http = new RecordedHttp().On("IWishlistService/GetWishlist", Wishlist).On("IStoreBrowseService/GetItems", Items);
        var lines = new List<string>();
        var r = await new SteamWishlist(new HttpClient(http), Id, ListSink.Logger(lines)).GetAsync();

        Assert.True(r.Answered);
        Assert.Equal(2, r.Games.Count);
        var hela = r.Games.Single(g => g.AppId == "3161310");
        Assert.Equal("Hela: of Mice & Magic", hela.Name);
        Assert.Equal(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), hela.ReleaseUtc);
        Assert.True(hela.ComingSoon);
        Assert.True(hela.ExactDate);
        Assert.Equal("https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/3161310/abc/library_600x900.jpg?t=1", hela.PosterUrl);
        Assert.EndsWith("abc/capsule_616x353.jpg?t=1", hela.WideUrl);
        var ill = r.Games.Single(g => g.AppId == "1757350");
        Assert.False(ill.ExactDate); // only "2027" is known
        Assert.Null(ill.PosterUrl);

        Assert.All(http.Requests, q => Assert.DoesNotContain("key=", q.RequestUri!.Query));
        Assert.Contains(Id, http.Requests[0].RequestUri!.Query);
        Assert.Contains("%22appid%22%3A3161310", http.Requests[1].RequestUri!.Query); // both ids in one store call
        Assert.Contains("%22appid%22%3A1757350", http.Requests[1].RequestUri!.Query);
        Assert.Contains(lines, l => l.Contains("wishlist") && l.Contains("2 games") && l.Contains("…0001"));
        Assert.DoesNotContain(lines, l => l.Contains(Id));
    }

    [Fact]
    public async Task An_empty_or_private_wishlist_says_so_and_asks_the_store_nothing()
    {
        var http = new RecordedHttp().On("IWishlistService/GetWishlist", """{"response":{}}""");
        var r = await new SteamWishlist(new HttpClient(http), Id, Serilog.Core.Logger.None).GetAsync();
        Assert.True(r.Answered);
        Assert.Empty(r.Games);
        Assert.Contains("private", r.Note);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task A_failed_read_is_not_an_answer_so_the_last_one_is_kept()
    {
        var http = new RecordedHttp().On("IWishlistService/GetWishlist", "busy", HttpStatusCode.ServiceUnavailable);
        var r = await new SteamWishlist(new HttpClient(http), Id, Serilog.Core.Logger.None).GetAsync();
        Assert.False(r.Answered);
        Assert.Contains("503", r.Note);

        var broken = new RecordedHttp().On("IWishlistService/GetWishlist", "{ not json");
        Assert.False((await new SteamWishlist(new HttpClient(broken), Id, Serilog.Core.Logger.None).GetAsync()).Answered);
    }

    [Fact]
    public void A_long_wishlist_is_asked_for_in_batches()
    {
        var ids = Enumerable.Range(1, SteamWishlist.Batch + 1).Select(i => i.ToString()).ToList();
        Assert.Equal(2, ids.Chunk(SteamWishlist.Batch).Count());
        Assert.StartsWith(SteamWishlist.ApiBase + "IStoreBrowseService/GetItems/v1/?input_json=", SteamWishlist.ItemsUrl(ids.Take(2)));
    }

    // --- the pick ---

    private static readonly DateTime Now = new(2026, 11, 20, 21, 0, 0); // a Friday evening, local
    private static DateTime Utc(int month, int day) => new(2026, month, day, 18, 0, 0, DateTimeKind.Utc);
    private static WishlistGame Game(string name, DateTime? release, bool comingSoon = true, bool exact = true) =>
        new(name.GetHashCode().ToString(), name, release, comingSoon, exact);
    private static IReadOnlyList<OutThisWeekPick> Pick(params WishlistGame[] games) => OutThisWeek.Pick(games, Now);

    [Fact]
    public void Only_a_known_day_within_a_week_either_way_counts()
    {
        var picks = Pick(
            Game("Today", Utc(11, 20)),
            Game("Thursday next", Utc(11, 26)),        // six days on: in
            Game("A week on", Utc(11, 27)),            // seven: out
            Game("Out Saturday last", Utc(11, 14), comingSoon: false), // six days ago: in
            Game("Too old", Utc(11, 13), comingSoon: false),
            Game("Only a year", Utc(11, 21), exact: false),            // "2026": never this week
            Game("No date", null),
            Game("Delayed", Utc(11, 18)));             // its day passed, still coming soon
        Assert.Equal(["Today", "Out Saturday last", "Thursday next"], picks.Select(p => p.Game.Name));
    }

    [Fact]
    public void Out_comes_first_newest_first_then_coming_soonest_first_with_plain_words()
    {
        var picks = Pick(
            Game("Tuesday", Utc(11, 24)),
            Game("Tomorrow", Utc(11, 21)),
            Game("Wednesday last", Utc(11, 18), comingSoon: false),
            Game("Yesterday", Utc(11, 19), comingSoon: false),
            Game("Today", Utc(11, 20)));
        Assert.Equal(["Today", "Yesterday", "Wednesday last", "Tomorrow", "Tuesday"], picks.Select(p => p.Game.Name));
        Assert.Equal(["Out today", "Out since yesterday", "Out since Wednesday", "Out tomorrow", "Out Tuesday"], picks.Select(p => p.When));
    }

    [Fact]
    public void The_release_day_is_the_stores_UTC_date_and_today_is_local()
    {
        // Steam keeps the 21st as 00:00 UTC; seen from UTC-5 that instant is the evening of the 20th,
        // but the game comes out on the 21st: "Out tomorrow" on Friday evening, not "Out today".
        var midnight = new WishlistGame("1", "Midnight", new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc), true, true);
        var friday = new DateTime(2026, 11, 20, 21, 0, 0, DateTimeKind.Local);
        var pick = Assert.Single(OutThisWeek.Pick([midnight], friday));
        Assert.Equal(new DateOnly(2026, 11, 21), pick.Day);
        Assert.Equal("Out tomorrow", pick.When);

        // Late on Friday local (already Saturday in UTC): today is still the local Friday.
        var friday0 = new WishlistGame("2", "Friday", new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc), true, true);
        Assert.Equal("Out today", Assert.Single(OutThisWeek.Pick([friday0], new DateTime(2026, 11, 20, 23, 30, 0))).When);
    }

    [Fact]
    public void A_game_is_named_once_and_at_most_ten_and_none_hides_the_row()
    {
        var once = new WishlistGame("1", "Once", Utc(11, 20), true, true);
        Assert.Single(OutThisWeek.Pick([once, once], Now));
        var many = Enumerable.Range(0, 15).Select(i => new WishlistGame(i.ToString(), "G" + i, Utc(11, 20), true, true));
        Assert.Equal(OutThisWeek.Most, OutThisWeek.Pick(many, Now).Count);
        Assert.Empty(OutThisWeek.Pick([], Now)); // empty: the row is hidden
    }

    [Fact]
    public void The_log_names_the_account_by_its_last_four_digits_only()
    {
        Assert.Equal("…0001", SteamWishlist.Masked(Id));
    }

    // --- the copy kept on the PC ---

    [Fact]
    public void The_kept_copy_is_this_accounts_and_is_asked_again_after_six_hours()
    {
        var files = new FakeFileSystem();
        var cache = new SteamWishlistCache(files, @"C:\data\" + SteamWishlistCache.FileName);
        Assert.Null(cache.Load(Id));
        var read = new DateTime(2026, 11, 20, 3, 0, 0, DateTimeKind.Utc);
        cache.Save(Id, [new WishlistGame("3161310", "Hela", Utc(12, 1), true, true, "p", "w")], read);

        var back = cache.Load(Id);
        Assert.NotNull(back);
        Assert.Equal(read, back.Value.ReadUtc);
        Assert.Equal("Hela", Assert.Single(back.Value.Games).Name);
        Assert.Null(cache.Load("76561198000000002")); // another account's list is not this one's

        Assert.False(SteamWishlistCache.Due(read, read.AddHours(5)));
        Assert.True(SteamWishlistCache.Due(read, read.AddHours(6)));
        Assert.True(SteamWishlistCache.Due(null, read));
        Assert.True(SteamWishlistCache.Due(read, read.AddHours(-1))); // the clock went back

        files.WriteAllText(@"C:\data\" + SteamWishlistCache.FileName, "{ not json");
        Assert.Null(cache.Load(Id)); // unreadable counts as none
    }
}

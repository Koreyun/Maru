using System.Net;
using System.Text.RegularExpressions;
using Couch.Library;
using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Tests.Library;

/// <summary>
/// A 16-game library like the owner's, and fake online services that answer for it the way
/// the real ones do: the Steam store knows every Steam game but has no age rating for
/// Deadlock, Lossless Scaling or Wallpaper Engine (nor has IGDB), and no store page matches
/// Fortnite. Every request is counted by service and by game; nothing touches the network.
/// </summary>
public sealed class OwnerLibraryWorld : HttpMessageHandler
{
    public const string Token = "tok-OWNER-5f8e2d";
    public const string TokenJson = """{"access_token":"tok-OWNER-5f8e2d","expires_in":5184000,"token_type":"bearer"}""";

    /// <summary>The three games no service has an age rating for.</summary>
    public static readonly string[] NoRating = ["Deadlock", "Lossless Scaling", "Wallpaper Engine"];

    private static readonly (string AppId, string Name)[] SteamGames =
    [
        ("1422450", "Deadlock"), ("993090", "Lossless Scaling"), ("431960", "Wallpaper Engine"),
        ("1091500", "Cyberpunk 2077"), ("1245620", "ELDEN RING"), ("1145350", "Hades II"),
        ("1086940", "Baldur's Gate 3"), ("730", "Counter-Strike 2"), ("367520", "Hollow Knight"),
        ("413150", "Stardew Valley"), ("620", "Portal 2"), ("2379780", "Balatro"),
        ("1174180", "Red Dead Redemption 2"),
    ];

    /// <summary>What the stores give on this PC, before any online look: Steam games have their local art and genres.</summary>
    public static LibraryScanResult Scan()
    {
        var steam = SteamGames.Select(g => new Game
        {
            Id = "steam:" + g.AppId, Store = GameStore.Steam, StoreId = g.AppId, Name = g.Name,
            // Steam's library cache has a cover and hero for each; the tools have no logo there.
            Artwork = new GameArtwork($@"C:\Steam\{g.AppId}\cover.jpg", $@"C:\Steam\{g.AppId}\hero.jpg",
                NoRating.Contains(g.Name) && g.Name != "Deadlock" ? null : $@"C:\Steam\{g.AppId}\logo.png"),
            Genres = [g.Name == "Wallpaper Engine" || g.Name == "Lossless Scaling" ? "Utilities" : "Action"],
        }).ToList();
        var epic = new List<Game> { new() { Id = "epic:Fortnite", Store = GameStore.Epic, StoreId = "Fortnite", Name = "Fortnite" } };
        var xbox = new List<Game> { new() { Id = "xbox:Forza", Store = GameStore.Xbox, StoreId = "Forza", Name = "Forza Horizon 5" } };
        var folder = new List<Game> { new() { Id = "folder:Celeste", Store = GameStore.Folder, StoreId = "Celeste", Name = "Celeste" } };
        return new([
            new ImportResult(GameStore.Steam, true, steam, [], []),
            new ImportResult(GameStore.Epic, true, epic, [], []),
            new ImportResult(GameStore.Xbox, true, xbox, [], []),
            new ImportResult(GameStore.Folder, true, folder, [], []),
        ]);
    }

    private readonly object _gate = new();

    /// <summary>Every request, as "service|game" (game empty for a sign-in or an image).</summary>
    public List<string> Asked { get; } = [];

    public int Count(string service) { lock (_gate) return Asked.Count(a => a.StartsWith(service + "|", StringComparison.Ordinal)); }

    /// <summary>Every request as its method, address and body, to see that none was sent twice.</summary>
    public List<string> Requests { get; } = [];

    public List<string> Headers { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        string url = Uri.UnescapeDataString(uri.ToString());
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_gate) { Headers.Add(request.Headers.ToString()); Requests.Add(request.Method + " " + url + " " + body); }
        (string Service, string Game, HttpStatusCode Status, string Body) r = Answer(uri, url, body);
        lock (_gate) Asked.Add(r.Service + "|" + r.Game);
        return new HttpResponseMessage(r.Status) { Content = new StringContent(r.Body) };
    }

    private static string? SteamName(string appId) => SteamGames.FirstOrDefault(g => g.AppId == appId).Name;

    private static (string, string, HttpStatusCode, string) Answer(Uri uri, string url, string body)
    {
        if (uri.Host == "store.steampowered.com")
        {
            if (url.Contains("appdetails?appids=", StringComparison.Ordinal))
            {
                string id = Regex.Match(url, @"appids=(\d+)").Groups[1].Value;
                string name = SteamName(id) ?? (id == "1551360" ? "Forza Horizon 5" : id == "504230" ? "Celeste" : "?");
                string ratings = NoRating.Contains(name) ? "" : """ "ratings":{"pegi":{"rating":"16"}}, """;
                return ("steamstore", name, HttpStatusCode.OK,
                    $$"""{"{{id}}":{"success":true,"data":{"type":"game","name":"{{name}}","short_description":"About {{name}}.",{{ratings}}"genres":[{"id":"1","description":"Action"}],"release_date":{"date":"1 Jan, 2020" """.TrimEnd() + "}}}}");
            }
            string term = Regex.Match(url, @"term=([^&]*)").Groups[1].Value;
            string items = term.Equals("Forza Horizon 5", StringComparison.OrdinalIgnoreCase) ? """{"type":"app","id":1551360,"name":"Forza Horizon 5"}"""
                : term.Equals("Celeste", StringComparison.OrdinalIgnoreCase) ? """{"type":"app","id":504230,"name":"Celeste"}"""
                : ""; // Fortnite is not on Steam
            return ("steamstore", term.Equals("fortnite", StringComparison.OrdinalIgnoreCase) ? "Fortnite" : term, HttpStatusCode.OK, $$"""{"total":0,"items":[{{items}}]}""");
        }
        if (uri.Host == "id.twitch.tv") return ("twitch", "", HttpStatusCode.OK, TokenJson);
        if (uri.Host == "api.igdb.com")
        {
            string name = Regex.Match(body, "search \"([^\"]*)\"").Groups[1].Value;
            string rating = NoRating.Contains(name) ? "" : """ "age_ratings":[{"organization":{"name":"PEGI"},"rating_category":{"rating":"Sixteen"}}], """;
            return ("igdb", name, HttpStatusCode.OK,
                $$"""[{"id":{{Math.Abs(name.GetHashCode(StringComparison.Ordinal)) % 100000}},"name":"{{name}}","summary":"IGDB on {{name}}.",{{rating}}"cover":{"image_id":"co{{name.Length}}"},"artworks":[{"image_id":"ar{{name.Length}}"}],"genres":[{"name":"Shooter"}]}]""");
        }
        if (uri.Host == "www.steamgriddb.com")
        {
            string path = uri.AbsolutePath;
            if (path.Contains("/search/autocomplete/", StringComparison.Ordinal))
            {
                string name = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
                return ("steamgriddb", name, HttpStatusCode.OK, $$"""{"success":true,"data":[{"id":{{name.Length}},"name":"{{name}}"}]}""");
            }
            string scope = Regex.Match(path, @"/(steam|game)/(\d+)").Groups[2].Value;
            string game = SteamName(scope) ?? scope;
            // The tools have no logo anywhere; everything else has one image of each kind.
            bool none = (game is "Lossless Scaling" or "Wallpaper Engine") && path.Contains("/logos/", StringComparison.Ordinal);
            string data = none ? "" : $$"""{"id":1,"url":"https://cdn2.steamgriddb.com/x/{{scope}}{{path.Split('/')[3]}}.png","width":600,"height":900}""";
            return ("steamgriddb", game, HttpStatusCode.OK, $$"""{"success":true,"data":[{{data}}]}""");
        }
        // Images: the CDNs answer; Steam's CDN has no logo for the tools.
        bool missing = uri.Host.EndsWith("steamstatic.com", StringComparison.Ordinal) && url.EndsWith("logo.png", StringComparison.Ordinal)
            && (url.Contains("/993090/", StringComparison.Ordinal) || url.Contains("/431960/", StringComparison.Ordinal));
        return ("image", "", missing ? HttpStatusCode.NotFound : HttpStatusCode.OK, "IMG");
    }
}

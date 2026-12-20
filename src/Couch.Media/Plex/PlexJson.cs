using System.Globalization;
using System.Text.Json;

namespace Couch.Media.Plex;

/// <summary>
/// Reads plex.tv's and a server's JSON. Plex is loose about types (an id may come as a number
/// or a string, a missing list is left out rather than empty), so every field is read leniently
/// and a field that is not there or not readable is null, never an exception.
/// </summary>
public static class PlexJson
{
    public static PlexPin Pin(JsonElement e) =>
        new(Long(e, "id") ?? throw new JsonException("the sign-in code has no id"),
            Str(e, "code") ?? throw new JsonException("the sign-in code has no code"),
            Time(e, "expiresAt"))
        {
            Lifetime = Long(e, "expiresIn") is > 0 and <= 86_400 and var s ? TimeSpan.FromSeconds(s)
                : Time(e, "expiresAt") is { } ends && Time(e, "createdAt") is { } made && ends > made ? ends - made : null,
        };

    private static DateTime? Time(JsonElement e, string name) =>
        DateTime.TryParse(Str(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>The token a linked code carries, or null while it is not linked yet.</summary>
    public static string? PinToken(JsonElement e) => Str(e, "authToken") is { Length: > 0 } t ? t : null;

    /// <summary>
    /// The servers in plex.tv's resources list (those that provide "server"), each with its own
    /// token; one without a token or an address is left out.
    /// </summary>
    public static IReadOnlyList<PlexServer> Servers(JsonElement root)
    {
        var list = new List<PlexServer>();
        if (root.ValueKind != JsonValueKind.Array) return list;
        foreach (var r in root.EnumerateArray())
        {
            if (Str(r, "provides") is not { } provides || !provides.Split(',').Contains("server")) continue;
            if (Str(r, "accessToken") is not { Length: > 0 } token || Str(r, "clientIdentifier") is not { Length: > 0 } id) continue;
            var connections = new List<PlexConnection>();
            if (r.TryGetProperty("connections", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var c in cs.EnumerateArray())
                    if (Str(c, "uri") is { } uri && Uri.TryCreate(uri.TrimEnd('/'), UriKind.Absolute, out var u))
                        connections.Add(new PlexConnection(u, Bool(c, "local"), Bool(c, "relay"), Bool(c, "IPv6")));
            if (connections.Count == 0) continue;
            bool owned = Bool(r, "owned");
            list.Add(new PlexServer(Str(r, "name") ?? "Plex", id, owned, owned ? null : Str(r, "sourceTitle"), token, connections));
        }
        return list;
    }

    /// <summary>The account's name for "Signed in as …": its username, else its title.</summary>
    public static string? UserName(JsonElement e) => Str(e, "username") is { Length: > 0 } u ? u : Str(e, "title");

    /// <summary>The films and shows libraries of a server's /library/sections.</summary>
    public static IReadOnlyList<PlexSection> Sections(JsonElement root)
    {
        var list = new List<PlexSection>();
        foreach (var d in Array(Container(root), "Directory"))
            if (Str(d, "key") is { } key && Str(d, "type") is "movie" or "show")
                list.Add(new PlexSection(key, Str(d, "type")!, Str(d, "title") ?? key));
        return list;
    }

    /// <summary>The MediaContainer's size and total (for paging), and its items.</summary>
    public static (IReadOnlyList<PlexItem> Items, int? Total) Items(JsonElement root)
    {
        var container = Container(root);
        var items = Array(container, "Metadata").Select(Item).Where(i => i is not null).Select(i => i!).ToList();
        return (items, Int(container, "totalSize"));
    }

    public static PlexItem? Item(JsonElement m)
    {
        if (Str(m, "ratingKey") is not { } key || Str(m, "type") is not { } type) return null;
        var versions = Array(m, "Media").Select(media => (IReadOnlyList<PlexPart>)Array(media, "Part")
                .Select(p => Long(p, "id") is { } id && Str(p, "key") is { } k ? new PlexPart(id, k, Long(p, "size") ?? 0, Str(p, "file")) { DurationMs = Long(p, "duration") } : null)
                .Where(p => p is not null).Select(p => p!).ToList())
            .Where(v => v.Count > 0).ToList();
        return new PlexItem(key, type, Str(m, "title") ?? "")
        {
            Year = Int(m, "year"),
            Summary = Str(m, "summary") is { Length: > 0 } s ? s : null,
            Thumb = Str(m, "thumb"),
            Art = Str(m, "art"),
            DurationMs = Long(m, "duration"),
            ViewOffsetMs = Long(m, "viewOffset"),
            ViewCount = Int(m, "viewCount") ?? 0,
            LastViewedAt = Long(m, "lastViewedAt"),
            AddedAt = Long(m, "addedAt"),
            ContentRating = Str(m, "contentRating"),
            ImdbRating = ImdbRating(m),
            Genres = Array(m, "Genre").Select(g => Str(g, "tag")).Where(t => t is { Length: > 0 }).Select(t => t!).ToList(),
            TmdbId = TmdbId(m),
            ImdbId = ImdbId(m),
            Cast = Array(m, "Role").Select(g => Str(g, "tag")).Where(t => t is { Length: > 0 }).Select(t => t!).ToList(),
            GrandparentRatingKey = Str(m, "grandparentRatingKey"),
            ParentRatingKey = Str(m, "parentRatingKey"),
            ParentIndex = Int(m, "parentIndex"),
            Index = Int(m, "index"),
            Aired = DateOnly.TryParseExact(Str(m, "originallyAvailableAt"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
            Versions = versions,
            VideoResolution = Array(m, "Media").Select(x => Str(x, "videoResolution")).FirstOrDefault(),
        };
    }

    /// <summary>
    /// The subtitle files a part has on the server beside it (streamType 3 with a key of its own:
    /// an .srt or .ass next to the video, or one Plex fetched). Those inside the video file are
    /// left out: the player reads them from the file itself.
    /// </summary>
    public static IReadOnlyList<PlexSubtitle> Subtitles(JsonElement root, long partId)
    {
        var parts = Array(Container(root), "Metadata").SelectMany(m => Array(m, "Media")).SelectMany(m => Array(m, "Part")).ToList();
        var part = parts.FirstOrDefault(p => Long(p, "id") == partId);
        if (part.ValueKind != JsonValueKind.Object) return [];
        return [.. Array(part, "Stream")
            .Where(s => Int(s, "streamType") == 3 && Str(s, "key") is { Length: > 0 })
            .Select(s => new PlexSubtitle(Str(s, "key")!, Str(s, "languageCode") ?? Str(s, "languageTag"), Str(s, "displayTitle") ?? Str(s, "title"), Str(s, "codec"), Bool(s, "forced")))];
    }

    /// <summary>
    /// Where the end credits start, from the item's markers (asked for with includeMarkers; there only
    /// once the server has looked for credits). A film with a scene in its credits has several: the
    /// first is where the film itself is over. Null when there are none.
    /// </summary>
    public static TimeSpan? CreditsStart(JsonElement root) =>
        Array(Container(root), "Metadata").SelectMany(m => Array(m, "Marker"))
            .Where(k => Str(k, "type") == "credits").Select(k => Long(k, "startTimeOffset")).Where(ms => ms > 0).Min() is { } first
            ? TimeSpan.FromMilliseconds(first) : null;

    private static JsonElement Container(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("MediaContainer", out var c) ? c : root;

    /// <summary>The TMDB id in an item's Guid list ([{"id":"tmdb://603"}, {"id":"imdb://…"}]), or null.</summary>
    internal static int? TmdbId(JsonElement m) =>
        Array(m, "Guid").Select(g => Str(g, "id")).Where(id => id is not null && id.StartsWith("tmdb://", StringComparison.OrdinalIgnoreCase))
            .Select(id => int.TryParse(id!["tmdb://".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : (int?)null)
            .FirstOrDefault(n => n is not null);

    /// <summary>The IMDb id in an item's Guid list, or null.</summary>
    internal static string? ImdbId(JsonElement m) =>
        Array(m, "Guid").Select(g => Str(g, "id")).Where(id => id is not null && id.StartsWith("imdb://", StringComparison.OrdinalIgnoreCase))
            .Select(id => Metadata.ImdbScores.ValidId(id!["imdb://".Length..])).FirstOrDefault(id => id is not null);

    /// <summary>
    /// IMDb's score, or null. A server gives one or two scores from a site its library is set to
    /// (Rotten Tomatoes, TMDB, IMDb) and names the site only in the picture beside each
    /// ("imdb://image.rating"), so a score without IMDb's picture is someone else's.
    /// </summary>
    internal static double? ImdbRating(JsonElement m)
    {
        foreach (string name in new[] { "audienceRating", "rating" })
            if (Str(m, name + "Image") is { } image && image.StartsWith("imdb://", StringComparison.OrdinalIgnoreCase) && Double(m, name) is > 0 and var score)
                return score;
        return null;
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    internal static string? Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static long? Long(JsonElement e, string name) =>
        long.TryParse(Str(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : null;

    private static int? Int(JsonElement e, string name) =>
        int.TryParse(Str(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    private static double? Double(JsonElement e, string name) =>
        double.TryParse(Str(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

    private static bool Bool(JsonElement e, string name) => Str(e, name) is "true" or "1";
}

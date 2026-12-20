using System.Text.Json;

namespace Couch.Media.Spotify;

/// <summary>
/// Reads the Spotify Web API's JSON as it is since February 2026 (in a playlist, "item" instead of
/// "track"). A field that is missing or not readable is null, and a list entry without an address
/// is left out (Spotify sends null entries for songs that went away).
/// </summary>
public static class SpotifyJson
{
    /// <summary>GET /me/player; null when nothing is playing or paused (an advert has no item either).</summary>
    public static SpotifyPlayback? Playback(JsonElement r)
    {
        if (Obj(r, "item") is not { } item || Str(item, "uri") is not { } uri) return null;
        string artist;
        string? art;
        if (Obj(item, "show") is { } show)
        {
            artist = Str(show, "name") ?? "";
            art = Image(item, 640) ?? Image(show, 640);
        }
        else
        {
            artist = Artists(item) ?? "";
            art = Image(Obj(item, "album"), 640);
        }
        return new(uri, Str(item, "name") ?? "", artist, art, Str(Obj(r, "context"), "uri"),
            Ms(r, "progress_ms") ?? TimeSpan.Zero, Ms(item, "duration_ms") ?? TimeSpan.Zero,
            Bool(r, "is_playing"), Bool(r, "shuffle_state"),
            Str(r, "repeat_state") switch { "context" => SpotifyRepeat.Context, "track" => SpotifyRepeat.Track, _ => SpotifyRepeat.Off },
            Obj(r, "device") is { } d ? Device(d) : null);
    }

    public static IReadOnlyList<SpotifyDevice> Devices(JsonElement r) => [.. Objects(r, "devices").Select(Device)];

    private static SpotifyDevice Device(JsonElement d) => new(Str(d, "id"), Str(d, "name") ?? "", Str(d, "type") ?? "",
        Bool(d, "is_active"), Bool(d, "is_restricted"), (int?)Num(d, "volume_percent"));

    /// <summary>A page of playlists (GET /me/playlists): who made each is said under it.</summary>
    public static IReadOnlyList<SpotifyTile> Playlists(JsonElement page) => Tiles(Objects(page, "items"), PlaylistTile);

    /// <summary>Recently played, one cover for each album (the latest song of each), at most <paramref name="most"/>.</summary>
    public static IReadOnlyList<SpotifyTile> Recent(JsonElement page, int most)
    {
        var tiles = Objects(page, "items").Select(i => Obj(i, "track")).OfType<JsonElement>().Select(t =>
            Obj(t, "album") is { } album && Str(album, "uri") is { } uri
                ? new SpotifyTile(uri, Str(album, "name") ?? "", Artists(t), Image(album, 300), SpotifyKind.Album)
                : TrackTile(t));
        return [.. tiles.OfType<SpotifyTile>().DistinctBy(t => t.Uri).Take(most)];
    }

    /// <summary>A page of songs: liked songs ("track" in each), a playlist's ("item", "track" before 2026) or an album's (the song itself).</summary>
    public static IReadOnlyList<SpotifyTile> Songs(JsonElement page, string? albumArt = null) =>
        Tiles(Objects(page, "items"), i =>
        {
            var song = TrackTile(Obj(i, "item") ?? Obj(i, "track") ?? i);
            return song is { Art: null } ? song with { Art = albumArt } : song;
        });

    public static SpotifyFound Found(JsonElement r)
    {
        IReadOnlyList<SpotifyTile> Of(string kind, Func<JsonElement, SpotifyTile?> tile) =>
            Obj(r, kind) is { } page ? Tiles(Objects(page, "items"), tile) : [];
        return new(Of("tracks", TrackTile), Of("albums", AlbumTile), Of("artists", ArtistTile), Of("playlists", PlaylistTile));
    }

    /// <summary>The song after this one ("title · artist"), or null.</summary>
    public static string? UpNext(JsonElement r)
    {
        if (Objects(r, "queue").Cast<JsonElement?>().FirstOrDefault() is not { } next || Str(next, "name") is not { } name) return null;
        return Artists(next) is { } who ? name + " · " + who : name;
    }

    /// <summary>Why, in an error answer: "reason" from the player's calls, "error" from the token page.</summary>
    public static string? ErrorReason(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return Str(doc.RootElement, "error") ?? Str(Obj(doc.RootElement, "error"), "reason");
        }
        catch (JsonException) { return null; }
    }

    private static SpotifyTile? TrackTile(JsonElement t)
    {
        // A song of the person's own files ("spotify:local:") cannot be started through the Web API.
        if (Str(t, "uri") is not { } uri || uri.StartsWith("spotify:local:", StringComparison.Ordinal)) return null;
        var show = Obj(t, "show");
        return new(uri, Str(t, "name") ?? "", Artists(t) ?? Str(show, "name"), Image(Obj(t, "album") ?? show, 300) ?? Image(t, 300),
            SpotifyKind.Track, Ms(t, "duration_ms"));
    }

    private static SpotifyTile? AlbumTile(JsonElement a) =>
        Str(a, "uri") is { } uri ? new(uri, Str(a, "name") ?? "", Artists(a), Image(a, 300), SpotifyKind.Album) : null;

    private static SpotifyTile? ArtistTile(JsonElement a) =>
        Str(a, "uri") is { } uri ? new(uri, Str(a, "name") ?? "", null, Image(a, 300), SpotifyKind.Artist) : null;

    private static SpotifyTile? PlaylistTile(JsonElement p) =>
        Str(p, "uri") is { } uri ? new(uri, Str(p, "name") ?? "", Str(Obj(p, "owner"), "display_name"), Image(p, 300), SpotifyKind.Playlist) : null;

    private static IReadOnlyList<SpotifyTile> Tiles(IEnumerable<JsonElement> items, Func<JsonElement, SpotifyTile?> tile) =>
        [.. items.Select(tile).OfType<SpotifyTile>().DistinctBy(t => t.Uri)];

    private static string? Artists(JsonElement? o)
    {
        var names = Objects(o, "artists").Select(a => Str(a, "name")).OfType<string>().Take(3).ToList();
        return names.Count == 0 ? null : string.Join(", ", names);
    }

    /// <summary>The smallest picture at least <paramref name="want"/> wide, else the first (Spotify lists the largest first).</summary>
    private static string? Image(JsonElement? o, int want)
    {
        string? best = null;
        double bestWidth = double.MaxValue;
        foreach (var image in Objects(o, "images"))
        {
            if (Str(image, "url") is not { } url) continue;
            best ??= url;
            if (Num(image, "width") is { } w && w >= want && w < bestWidth) { bestWidth = w; best = url; }
        }
        return best;
    }

    private static JsonElement? Obj(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static IEnumerable<JsonElement> Objects(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object) : [];

    private static string? Str(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d : null;

    private static TimeSpan? Ms(JsonElement e, string name) => Num(e, name) is { } ms ? TimeSpan.FromMilliseconds(ms) : null;
}

using System.Text.Json;

namespace Couch.Library.Metadata;

/// <summary>One downloadable form of a Steam store trailer.</summary>
/// <param name="Container">"webm" or "mp4".</param>
/// <param name="Quality">"480" (the small one) or "max".</param>
public sealed record SteamTrailerFile(long MovieId, string MovieName, bool Highlight, string Container, string Quality, string Url);

/// <summary>
/// The trailers in a Steam store appdetails answer ("movies"), for the shelf's ambient preview.
/// Each movie has webm and mp4 files at "480" and "max";
/// the preview wants the smallest: the store's highlighted movie (its micro-trailer is the first
/// one the store shows), webm 480, then mp4 480, then the large ones. Movies the store now
/// offers only as streams (dash_*, hls_*) are skipped: a stream cannot be kept in the cache.
/// Reads the same cached answer the library's Steam details use.
/// </summary>
public static class SteamTrailers
{
    private static readonly (string Container, string Quality)[] Order = [("webm", "480"), ("mp4", "480"), ("webm", "max"), ("mp4", "max")];

    /// <summary>Every downloadable file in the answer, in the store's movie order; empty when there
    /// are none or it is not an answer for this app.</summary>
    public static IReadOnlyList<SteamTrailerFile> Parse(string appId, string json)
    {
        var files = new List<SteamTrailerFile>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty(appId, out var entry) || !entry.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object
                || !d.TryGetProperty("movies", out var movies) || movies.ValueKind != JsonValueKind.Array) return files;
            foreach (var m in movies.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object) continue;
                long id = m.TryGetProperty("id", out var i) && i.TryGetInt64(out long n) ? n : 0;
                string name = m.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String ? nm.GetString() ?? "" : "";
                bool highlight = m.TryGetProperty("highlight", out var h) && h.ValueKind == JsonValueKind.True;
                foreach (var (container, quality) in Order)
                    if (m.TryGetProperty(container, out var c) && c.ValueKind == JsonValueKind.Object
                        && c.TryGetProperty(quality, out var u) && u.ValueKind == JsonValueKind.String
                        && u.GetString() is { Length: > 0 } url && IsSteamCdn(url))
                        files.Add(new SteamTrailerFile(id, name, highlight, container, quality, Https(url)));
            }
        }
        catch (JsonException) { }
        return files;
    }

    /// <summary>The file the preview downloads: the highlighted movie's smallest file, else the first
    /// movie's; null when there is none.</summary>
    public static SteamTrailerFile? Smallest(IReadOnlyList<SteamTrailerFile> files)
    {
        if (files.Count == 0) return null;
        long movie = (files.FirstOrDefault(f => f.Highlight) ?? files[0]).MovieId;
        return files.Where(f => f.MovieId == movie)
            .OrderBy(f => Array.IndexOf(Order, (f.Container, f.Quality)))
            .First();
    }

    /// <summary>Only Steam's own servers: an answer pointing anywhere else is not followed.</summary>
    public static bool IsSteamCdn(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
        && (u.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".steampowered.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.EndsWith(".akamaihd.net", StringComparison.OrdinalIgnoreCase));

    private static string Https(string url) => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + url[7..] : url;
}

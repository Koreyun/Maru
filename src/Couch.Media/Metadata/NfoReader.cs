using System.Globalization;
using System.Text.RegularExpressions;
using Couch.Media.Scanning;

namespace Couch.Media.Metadata;

/// <summary>What a .nfo says the film or show is: a TMDB id, an IMDb id, or both.</summary>
public sealed record NfoIds(int? TmdbId, string? ImdbId, NfoKind Kind = NfoKind.Unknown)
{
    public bool IsEmpty => TmdbId is null && ImdbId is null;

    /// <summary>The TMDB id when it can name a film (a TMDB address for a show names a show, not a film).</summary>
    public int? FilmTmdbId => Kind == NfoKind.Show ? null : TmdbId;

    /// <summary>The TMDB id when it can name a show.</summary>
    public int? ShowTmdbId => Kind == NfoKind.Film ? null : TmdbId;

    public override string ToString() =>
        string.Join(", ", new[] { TmdbId is { } t ? $"TMDB {t}" : null, ImdbId is { } i ? $"IMDb {i}" : null }.OfType<string>());
}

/// <summary>Which kind a TMDB address named (themoviedb.org/movie/... or /tv/...); Unknown for a plain id tag.</summary>
public enum NfoKind
{
    Unknown,
    Film,
    Show,
}

/// <summary>
/// Reads the ids out of a .nfo beside a film or in a show's folder, the way Kodi honours them
/// before any search (Kodi's NFO handling: CNfoFile in xbmc/NfoFile.cpp, ported in our own
/// words). Two forms are understood, and both may be in one file:
/// <list type="bullet">
/// <item>Kodi's XML: &lt;uniqueid type="tmdb"&gt;603&lt;/uniqueid&gt;, &lt;uniqueid type="imdb"&gt;tt0133093&lt;/uniqueid&gt;,
/// the older &lt;tmdbid&gt;, &lt;imdbid&gt; (or &lt;imdb_id&gt;), and &lt;id&gt; holding an IMDb id.</item>
/// <item>A bare address on a line: https://www.themoviedb.org/movie/603-the-matrix,
/// https://www.themoviedb.org/tv/1396, https://www.imdb.com/title/tt0133093/.</item>
/// </list>
/// Read only: Maru never writes a .nfo.
/// </summary>
public static class NfoReader
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex UniqueTmdb = new(@"<uniqueid\b[^>]*\btype\s*=\s*[""']tmdb[""'][^>]*>\s*(\d+)\s*</uniqueid>", Options);
    private static readonly Regex UniqueImdb = new(@"<uniqueid\b[^>]*\btype\s*=\s*[""']imdb[""'][^>]*>\s*(tt\d{5,})\s*</uniqueid>", Options);
    private static readonly Regex TmdbTag = new(@"<tmdb_?id>\s*(\d+)\s*</tmdb_?id>", Options);
    private static readonly Regex ImdbTag = new(@"<(imdb_?id|id)>\s*(tt\d{5,})\s*</\1>", Options);
    private static readonly Regex TmdbUrl = new(@"themoviedb\.org/(?:[a-z]{2}(?:-[A-Z]{2})?/)?(movie|tv)/(\d+)", Options);
    private static readonly Regex ImdbUrl = new(@"imdb\.com/(?:[a-z]{2}/)?title/(tt\d{5,})", Options);

    /// <summary>The ids in a .nfo's text, or null when it names none.</summary>
    public static NfoIds? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        int? tmdb = null;
        string? imdb = null;
        var kind = NfoKind.Unknown;

        if (UniqueTmdb.Match(text) is { Success: true } u) tmdb = Int(u.Groups[1].Value);
        else if (TmdbTag.Match(text) is { Success: true } t) tmdb = Int(t.Groups[1].Value);
        if (UniqueImdb.Match(text) is { Success: true } ui) imdb = ui.Groups[1].Value;
        else if (ImdbTag.Match(text) is { Success: true } it) imdb = it.Groups[2].Value;

        // A bare address (alone, or after the XML in Kodi's "combination" form) says what it is.
        if (TmdbUrl.Match(text) is { Success: true } url && Int(url.Groups[2].Value) is { } fromUrl)
        {
            tmdb ??= fromUrl;
            if (tmdb == fromUrl) kind = url.Groups[1].Value.Equals("tv", StringComparison.OrdinalIgnoreCase) ? NfoKind.Show : NfoKind.Film;
        }
        if (imdb is null && ImdbUrl.Match(text) is { Success: true } iu) imdb = iu.Groups[1].Value;

        var ids = new NfoIds(tmdb, imdb?.ToLowerInvariant(), kind);
        return ids.IsEmpty ? null : ids;
    }

    /// <summary>
    /// The .nfo for a film: "&lt;file name&gt;.nfo" beside it (a stacked film's "cd1" left off too),
    /// else "movie.nfo" when the film has its folder to itself (as for "poster.jpg").
    /// </summary>
    public static (string Path, NfoIds Ids)? ForFilm(IMediaFileSystem files, string videoPath, bool ownFolder)
    {
        string dir = Path.GetDirectoryName(videoPath) ?? "";
        string name = Path.GetFileNameWithoutExtension(videoPath);
        var names = new List<string> { name };
        if (Parsing.FilenameParser.SharedName(name) is { } shared) names.Add(shared);
        if (ownFolder) names.Add("movie");
        return First(files, dir, names);
    }

    /// <summary>The .nfo for a show: "tvshow.nfo" in the show's folder.</summary>
    public static (string Path, NfoIds Ids)? ForShow(IMediaFileSystem files, string showFolder) => First(files, showFolder, ["tvshow"]);

    private static (string Path, NfoIds Ids)? First(IMediaFileSystem files, string dir, IEnumerable<string> names)
    {
        foreach (var n in names)
        {
            string path = Path.Combine(dir, n + ".nfo");
            if (!files.FileExists(path)) continue;
            if (Parse(files.ReadText(path)) is { } ids) return (path, ids);
        }
        return null;
    }

    private static int? Int(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i > 0 ? i : null;
}

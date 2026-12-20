using System.Globalization;
using Couch.Core.Logging;

namespace Couch.Media.Data;

/// <summary>
/// A match the person chose by hand: the film or show
/// the files name (<see cref="FileTitle"/> and <see cref="FileYear"/>, as the films and shows
/// tables keep them) is the TMDB entry <see cref="TmdbId"/>, shown as <see cref="Title"/> and
/// <see cref="Year"/>. Kept by the name the files give rather than by row id, so it outlives a
/// rescan, and even the film leaving the library while its drive is away and coming back.
/// </summary>
public sealed record IdentifyPin(string Kind, string FileTitle, int? FileYear, int TmdbId, string? Title, int? Year, DateTime PinnedUtc)
{
    public const string FilmKind = "film", ShowKind = "show";
}

// The media_identify side table. Like file_settings it is made with IF NOT EXISTS the first time
// it is needed and never counted in user_version, so the installed build still opens media.db
// and never reads it. Pins are not removed when a film leaves the library: the same files coming
// back (a drive that was away) find their choice again.
public sealed partial class MediaDatabase
{
    private const string IdentifyTable = """
        CREATE TABLE IF NOT EXISTS media_identify (
            kind TEXT NOT NULL,
            title TEXT NOT NULL COLLATE NOCASE,
            year INTEGER NOT NULL DEFAULT 0,
            tmdb_id INTEGER NOT NULL,
            shown_title TEXT,
            shown_year INTEGER,
            pinned_utc TEXT NOT NULL,
            PRIMARY KEY (kind, title, year)
        )
        """;

    private bool _identifyReady;

    private void EnsureIdentify()
    {
        if (_identifyReady) return;
        EnsureSideTable("media_identify", IdentifyTable);
        _identifyReady = true;
    }

    /// <summary>The film's pinned match, or null when it is matched automatically.</summary>
    public IdentifyPin? FilmPin(Film film) => Pin(IdentifyPin.FilmKind, film.Title, film.Year);

    /// <summary>The show's pinned match, or null.</summary>
    public IdentifyPin? ShowPin(Show show) => Pin(IdentifyPin.ShowKind, show.Title, show.Year);

    private IdentifyPin? Pin(string kind, string title, int? year)
    {
        EnsureIdentify();
        return Query("SELECT kind, title, year, tmdb_id, shown_title, shown_year, pinned_utc FROM media_identify WHERE kind = $k AND title = $t AND year = IFNULL($y, 0)",
            ReadPin, ("$k", kind), ("$t", title), ("$y", year)).FirstOrDefault();
    }

    /// <summary>Every pin of one kind, by the files' title and year (the library's titles read through them).</summary>
    public IReadOnlyDictionary<(string Title, int Year), IdentifyPin> Pins(string kind)
    {
        EnsureIdentify();
        var pins = new Dictionary<(string, int), IdentifyPin>(PinKeyComparer.Instance);
        foreach (var p in Query("SELECT kind, title, year, tmdb_id, shown_title, shown_year, pinned_utc FROM media_identify WHERE kind = $k", ReadPin, ("$k", kind)))
            pins[(p.FileTitle, p.FileYear ?? 0)] = p;
        return pins;
    }

    /// <summary>Pins the film to a TMDB entry (Identify): from now on no scan matches it by name.</summary>
    public bool PinFilm(long filmId, int tmdbId, string? title, int? year) =>
        Films().FirstOrDefault(f => f.Id == filmId) is { } f && SavePin(IdentifyPin.FilmKind, f.Title, f.Year, tmdbId, title, year);

    public bool PinShow(long showId, int tmdbId, string? title, int? year) =>
        Shows().FirstOrDefault(s => s.Id == showId) is { } s && SavePin(IdentifyPin.ShowKind, s.Title, s.Year, tmdbId, title, year);

    /// <summary>Undo identify: back to matching by name. True when there was a pin.</summary>
    public bool UnpinFilm(long filmId) => Films().FirstOrDefault(f => f.Id == filmId) is { } f && DeletePin(IdentifyPin.FilmKind, f.Title, f.Year);

    public bool UnpinShow(long showId) => Shows().FirstOrDefault(s => s.Id == showId) is { } s && DeletePin(IdentifyPin.ShowKind, s.Title, s.Year);

    private bool SavePin(string kind, string fileTitle, int? fileYear, int tmdbId, string? title, int? year)
    {
        EnsureIdentify();
        var before = Pin(kind, fileTitle, fileYear);
        Exec("""
             INSERT INTO media_identify (kind, title, year, tmdb_id, shown_title, shown_year, pinned_utc)
             VALUES ($k, $t, IFNULL($y, 0), $id, $st, $sy, $at)
             ON CONFLICT (kind, title, year) DO UPDATE SET
               tmdb_id = excluded.tmdb_id, shown_title = excluded.shown_title, shown_year = excluded.shown_year, pinned_utc = excluded.pinned_utc
             """,
            ("$k", kind), ("$t", fileTitle), ("$y", fileYear), ("$id", tmdbId), ("$st", title), ("$sy", year), ("$at", Stamp(_utcNow())));
        _log.Line($"media: {kind} \"{fileTitle}\"{YearText(fileYear)} identified by hand as TMDB {tmdbId} \"{title}\"{YearText(year)}" +
                  (before is null ? "" : $" (was TMDB {before.TmdbId.ToString(CultureInfo.InvariantCulture)})"));
        return true;
    }

    private bool DeletePin(string kind, string fileTitle, int? fileYear)
    {
        EnsureIdentify();
        var before = Pin(kind, fileTitle, fileYear);
        if (before is null) return false;
        Exec("DELETE FROM media_identify WHERE kind = $k AND title = $t AND year = IFNULL($y, 0)", ("$k", kind), ("$t", fileTitle), ("$y", fileYear));
        _log.Line($"media: {kind} \"{fileTitle}\"{YearText(fileYear)}: identify undone (was TMDB {before.TmdbId}); matched by name again");
        return true;
    }

    /// <summary>
    /// Forgets a film's online match (its TMDB id, overview, artwork, genres, full record and
    /// when it was looked up), so the next match fills it afresh: after Identify or its undo.
    /// </summary>
    public void ClearFilmMatch(long filmId)
    {
        Exec("UPDATE films SET tmdb_id = NULL, overview = NULL, poster = NULL, fanart = NULL, genres = NULL, match_checked_utc = NULL WHERE id = $id", ("$id", filmId));
        Exec("DELETE FROM media_extras WHERE kind = 'film' AND item_id = $id", ("$id", filmId));
    }

    /// <summary>The same for a show, with what its episodes and seasons took from the old match.</summary>
    public void ClearShowMatch(long showId)
    {
        Exec("UPDATE shows SET tmdb_id = NULL, overview = NULL, poster = NULL, fanart = NULL, genres = NULL, match_checked_utc = NULL WHERE id = $id", ("$id", showId));
        Exec("DELETE FROM media_extras WHERE kind = 'show' AND item_id = $id", ("$id", showId));
        // The titles too: they came from the old match, and one the new show lacks kept its name for
        // good. Each goes back to what its file's name says (the first episode of a file, as the scan does).
        var files = Query("SELECT e.id, e.number, f.path FROM episodes e JOIN seasons s ON s.id = e.season_id LEFT JOIN files f ON f.id = e.file_id WHERE s.show_id = $id",
            r => (Id: r.GetInt64(0), Number: r.GetInt32(1), Path: Str(r, 2)), ("$id", showId)).ToList();
        Exec("UPDATE episodes SET title = NULL, overview = NULL, thumb = NULL, aired = NULL WHERE season_id IN (SELECT id FROM seasons WHERE show_id = $id)", ("$id", showId));
        var parser = new Couch.Media.Parsing.FilenameParser();
        foreach (var (id, number, path) in files)
        {
            if (path is null || parser.Parse(path) is not { EpisodeTitle: { } title } parsed || parsed.Episodes.FirstOrDefault() != number) continue;
            Exec("UPDATE episodes SET title = $t WHERE id = $id", ("$id", id), ("$t", title));
        }
        Exec("UPDATE seasons SET poster = NULL WHERE show_id = $id", ("$id", showId));
    }

    private static IdentifyPin ReadPin(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetInt32(2) is var y && y != 0 ? y : null, r.GetInt32(3), Str(r, 4), Int(r, 5), Time(r, 6)!.Value);

    private static string YearText(int? year) => year is { } y ? $" ({y.ToString(CultureInfo.InvariantCulture)})" : "";

    /// <summary>Titles compared without regard to case, as the table's NOCASE does.</summary>
    private sealed class PinKeyComparer : IEqualityComparer<(string Title, int Year)>
    {
        public static readonly PinKeyComparer Instance = new();
        public bool Equals((string Title, int Year) a, (string Title, int Year) b) => a.Year == b.Year && string.Equals(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string Title, int Year) k) => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Title), k.Year);
    }
}

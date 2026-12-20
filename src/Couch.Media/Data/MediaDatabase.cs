using System.Globalization;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Media.Scanning;
using Microsoft.Data.Sqlite;
using Serilog;

namespace Couch.Media.Data;

/// <summary>
/// The film and show library: %LOCALAPPDATA%\Maru\media.db (the path is passed in).
/// Films, shows, seasons, episodes, the files behind them, and per-file resume position and
/// watched state. The schema version is SQLite's user_version; each version's script runs
/// once, in order, inside a transaction. A database from a newer Couch is refused rather than
/// guessed at, so a downgrade never damages it.
/// Not thread-safe: one instance per thread (SQLite itself handles several connections).
/// </summary>
public sealed partial class MediaDatabase : IDisposable
{
    /// <summary>The version this build writes. Add a script to <see cref="Migrations"/> to raise
    /// it.</summary>
    public const int SchemaVersion = 2;

    private static readonly string[][] Migrations =
    [
        // 0 -> 1
        [
            """
            CREATE TABLE films (
                id INTEGER PRIMARY KEY,
                title TEXT NOT NULL,
                year INTEGER,
                tmdb_id INTEGER,
                overview TEXT,
                poster TEXT,
                fanart TEXT,
                match_checked_utc TEXT,
                added_utc TEXT NOT NULL
            )
            """,
            "CREATE UNIQUE INDEX films_title_year ON films (title COLLATE NOCASE, IFNULL(year, 0))",
            """
            CREATE TABLE shows (
                id INTEGER PRIMARY KEY,
                title TEXT NOT NULL,
                year INTEGER,
                tmdb_id INTEGER,
                overview TEXT,
                poster TEXT,
                fanart TEXT,
                match_checked_utc TEXT,
                added_utc TEXT NOT NULL
            )
            """,
            "CREATE UNIQUE INDEX shows_title_year ON shows (title COLLATE NOCASE, IFNULL(year, 0))",
            """
            CREATE TABLE seasons (
                id INTEGER PRIMARY KEY,
                show_id INTEGER NOT NULL REFERENCES shows (id) ON DELETE CASCADE,
                number INTEGER NOT NULL,
                poster TEXT,
                UNIQUE (show_id, number)
            )
            """,
            """
            CREATE TABLE files (
                id INTEGER PRIMARY KEY,
                path TEXT NOT NULL COLLATE NOCASE UNIQUE,
                size INTEGER NOT NULL,
                mtime_ticks INTEGER NOT NULL,
                film_id INTEGER REFERENCES films (id) ON DELETE SET NULL,
                part INTEGER,
                added_utc TEXT NOT NULL
            )
            """,
            """
            CREATE TABLE episodes (
                id INTEGER PRIMARY KEY,
                season_id INTEGER NOT NULL REFERENCES seasons (id) ON DELETE CASCADE,
                number INTEGER NOT NULL,
                title TEXT,
                overview TEXT,
                thumb TEXT,
                aired TEXT,
                file_id INTEGER REFERENCES files (id) ON DELETE SET NULL,
                UNIQUE (season_id, number)
            )
            """,
            "CREATE INDEX episodes_file ON episodes (file_id)",
            "CREATE INDEX files_film ON files (film_id)",
            """
            CREATE TABLE playstate (
                file_id INTEGER PRIMARY KEY REFERENCES files (id) ON DELETE CASCADE,
                resume_seconds REAL,
                duration_seconds REAL,
                play_count INTEGER NOT NULL DEFAULT 0,
                last_played_utc TEXT
            )
            """,
        ],
        // 1 -> 2: TMDB's genres, one per line.
        [
            "ALTER TABLE films ADD COLUMN genres TEXT",
            "ALTER TABLE shows ADD COLUMN genres TEXT",
        ],
    ];

    /// <summary>
    /// Tables added after schema 2, made on every open with IF NOT EXISTS and never counted in
    /// user_version: an older Maru still opens media.db (it refuses only a higher user_version)
    /// and simply does not read them. Append only.
    /// </summary>
    private static readonly string[] SideTables =
    [
        // TMDB's full record for a film or show (MediaExtras); kind is 'film' or 'show'.
        """
        CREATE TABLE IF NOT EXISTS media_extras (
            kind TEXT NOT NULL,
            item_id INTEGER NOT NULL,
            runtime_minutes INTEGER,
            certification TEXT,
            rating REAL,
            cast_names TEXT,
            collection_id INTEGER,
            collection_name TEXT,
            checked_utc TEXT,
            PRIMARY KEY (kind, item_id)
        )
        """,
        // The highest number ever given: files in row k = 0 (see AddFile), films in 1, shows in 2 (see NewNumber).
        """
        CREATE TABLE IF NOT EXISTS file_ids (
            k INTEGER PRIMARY KEY,
            last INTEGER NOT NULL
        )
        """,
    ];

    private readonly SqliteConnection _db;
    private readonly bool _readOnly;

    /// <summary>
    /// A side table made the first time it is used. On a read-only connection nothing in the file
    /// may be made (SQLite counts even CREATE TABLE IF NOT EXISTS as a write): the table is read
    /// where it is, or, missing, an empty one stands in for this connection only (TEMP).
    /// </summary>
    private void EnsureSideTable(string name, string createSql)
    {
        if (!_readOnly) { Exec(createSql); return; }
        bool there = Convert.ToInt64(Scalar("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = $n", ("$n", name)), CultureInfo.InvariantCulture) > 0;
        if (!there) Exec(createSql.Replace("CREATE TABLE IF NOT EXISTS", "CREATE TEMP TABLE IF NOT EXISTS", StringComparison.Ordinal));
    }
    private readonly ILogger _log;
    private readonly Func<DateTime> _utcNow;

    private MediaDatabase(SqliteConnection connection, ILogger log, Func<DateTime>? utcNow, bool readOnly = false)
    {
        _readOnly = readOnly;
        _db = connection;
        _log = log;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _db.Open();
        if (readOnly)
        {
            // A reader never migrates: a library at another schema version is not read at all.
            if (Version != SchemaVersion) { _db.Dispose(); throw new InvalidOperationException($"media.db is schema version {Version}, this reader reads {SchemaVersion}"); }
            return;
        }
        Exec("PRAGMA foreign_keys = ON");
        Migrate();
    }

    /// <summary>
    /// A second connection that only reads (Mode=ReadOnly), for a worker: media.db is in WAL mode,
    /// so it reads a consistent snapshot without blocking the shell's own connection or being
    /// blocked by it. Never migrates or creates anything; throws when the file is missing or at
    /// another schema version (the caller falls back to the shell's connection).
    /// </summary>
    public static MediaDatabase OpenReadOnly(string path, ILogger log)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("no media.db yet", path);
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        return new MediaDatabase(new SqliteConnection(cs.ToString()), log, null, readOnly: true);
    }

    /// <summary>Runs <paramref name="read"/> inside one read transaction, so everything it reads
    /// comes from the same moment.</summary>
    public T InOneRead<T>(Func<T> read)
    {
        // A plain BEGIN (not a SqliteTransaction object): the helpers' commands then need no
        // transaction of their own, and SQLite holds one read snapshot until COMMIT.
        Exec("BEGIN");
        try { return read(); }
        finally { Exec("COMMIT"); }
    }

    /// <summary>%LOCALAPPDATA%\Maru\media.db</summary>
    public static string DefaultPath(IAppPaths paths) => Path.Combine(paths.DataDirectory, "media.db");

    /// <summary>Opens (or creates) the library at <paramref name="path"/>, creating its folder.</summary>
    public static MediaDatabase Open(string path, ILogger log, Func<DateTime>? utcNow = null)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false };
        var db = new MediaDatabase(new SqliteConnection(cs.ToString()), log, utcNow);
        db.Exec("PRAGMA journal_mode = WAL");
        return db;
    }

    /// <summary>A private library in memory, gone when disposed. For tests and dry runs.</summary>
    public static MediaDatabase OpenInMemory(ILogger log, Func<DateTime>? utcNow = null) =>
        new(new SqliteConnection("Data Source=:memory:"), log, utcNow);

    public int Version => Convert.ToInt32(Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);

    public void Dispose() => _db.Dispose();

    private void Migrate()
    {
        int from = Version;
        if (from > SchemaVersion)
            throw new InvalidOperationException(
                $"media.db is schema version {from}, newer than this Maru understands ({SchemaVersion}); update Maru or remove media.db");
        for (int v = from; v < SchemaVersion; v++)
        {
            using var tx = _db.BeginTransaction();
            // Read again under the write lock: another Maru process may have run this step
            // since the version was read, and running it twice throws ("duplicate column").
            int now;
            using (var check = Command("PRAGMA user_version", tx, []))
                now = Convert.ToInt32(check.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (now != v)
            {
                tx.Rollback();
                if (now > SchemaVersion)
                    throw new InvalidOperationException(
                        $"media.db is schema version {now}, newer than this Maru understands ({SchemaVersion}); update Maru or remove media.db");
                v = now - 1;
                continue;
            }
            foreach (var sql in Migrations[v]) Exec(sql, tx);
            Exec($"PRAGMA user_version = {v + 1}", tx);
            tx.Commit();
            _log.Line($"media: library schema {v} -> {v + 1}");
        }
        foreach (var sql in SideTables) Exec(sql);
        // Columns added to a side table later (visual upgrade 3, the title logo): older Maru
        // names its columns, so it reads the table as before.
        foreach (var (column, type) in LateExtrasColumns)
            if (!HasExtrasColumn(column)) Exec($"ALTER TABLE media_extras ADD COLUMN {column} {type}");
    }

    /// <summary>
    /// Columns added to media_extras after it was first made, in the order they came (Migrate adds
    /// each one). A read-only connection never migrates, and the first start after an update reads
    /// ahead before the shell's own connection has added them: it reads NULL for a column the file
    /// does not have yet (<see cref="ExtrasColumns"/>) instead of failing. Append only.
    /// </summary>
    private static readonly (string Column, string Type)[] LateExtrasColumns = [("logo_url", "TEXT"), ("imdb_id", "TEXT"), ("imdb_rating", "REAL")];

    private bool HasExtrasColumn(string column) =>
        Convert.ToInt64(Scalar("SELECT count(*) FROM pragma_table_info('media_extras') WHERE name = $c", ("$c", column)), CultureInfo.InvariantCulture) > 0;

    private SqliteTransaction? _tx;

    /// <summary>Groups changes so a scan lands all at once (and fast). Not committed = rolled back on
    /// dispose.</summary>
    public Batch BeginBatch()
    {
        if (_tx is not null) throw new InvalidOperationException("a batch is already open");
        _tx = _db.BeginTransaction();
        return new Batch(this);
    }

    public sealed class Batch(MediaDatabase owner) : IDisposable
    {
        public void Commit()
        {
            owner._tx?.Commit();
            owner._tx?.Dispose();
            owner._tx = null;
        }

        public void Dispose()
        {
            if (owner._tx is null) return;
            owner._tx.Rollback();
            owner._tx.Dispose();
            owner._tx = null;
        }
    }

    // ---- files ----

    public IReadOnlyList<KnownFile> KnownFiles() =>
        Query("SELECT path, size, mtime_ticks FROM files", r => new KnownFile(r.GetString(0), r.GetInt64(1), new DateTime(r.GetInt64(2), DateTimeKind.Utc)));

    /// <summary>Files linked to no film and no episode (a second copy of an episode, or something the
    /// parser left out).</summary>
    public IReadOnlyList<MediaFile> UnlinkedFiles() =>
        Query("SELECT id, path, size, mtime_ticks, film_id, part, added_utc FROM files WHERE film_id IS NULL AND id NOT IN (SELECT file_id FROM episodes WHERE file_id IS NOT NULL) ORDER BY added_utc DESC, id DESC", ReadFile);

    /// <summary>Links the file to the episode only when the episode has no file; true when it did.</summary>
    public bool LinkEpisodeIfFree(long episodeId, long fileId) =>
        Exec("UPDATE episodes SET file_id = $f WHERE id = $id AND file_id IS NULL", ("$id", episodeId), ("$f", fileId)) > 0;

    public IReadOnlyList<MediaFile> Files() =>
        Query("SELECT id, path, size, mtime_ticks, film_id, part, added_utc FROM files", ReadFile);

    public MediaFile? FileByPath(string path) =>
        Query("SELECT id, path, size, mtime_ticks, film_id, part, added_utc FROM files WHERE path = $p", ReadFile, ("$p", path)).FirstOrDefault();

    public MediaFile? FileById(long id) =>
        Query("SELECT id, path, size, mtime_ticks, film_id, part, added_utc FROM files WHERE id = $id", ReadFile, ("$id", id)).FirstOrDefault();

    public IReadOnlyList<MediaFile> FilesOfFilm(long filmId) =>
        Query("SELECT id, path, size, mtime_ticks, film_id, part, added_utc FROM files WHERE film_id = $f ORDER BY IFNULL(part, 0), path", ReadFile, ("$f", filmId));

    /// <summary>Every film's files in one read (the films list: one query, not one per film), in
    /// <see cref="FilesOfFilm"/>'s order.</summary>
    public IReadOnlyDictionary<long, IReadOnlyList<MediaFile>> FilesOfFilms() =>
        Query("SELECT id, path, size, mtime_ticks, film_id, part, added_utc FROM files WHERE film_id IS NOT NULL ORDER BY film_id, IFNULL(part, 0), path", ReadFile)
            .GroupBy(f => f.FilmId!.Value).ToDictionary(g => g.Key, g => (IReadOnlyList<MediaFile>)[.. g]);

    /// <summary>
    /// Adds a file under a number no file has had before. SQLite gives a new row the highest
    /// number plus one, so a file added after the newest one was deleted took its number, and
    /// with it the old file's kept subtitles (subtitles\&lt;id&gt;), its scrub thumbnails
    /// (trickplay\&lt;id&gt;, frames of the old video kept) and anything else filed under it.
    /// The highest number given is kept in file_ids.
    /// </summary>
    public long AddFile(MediaFileInfo file)
    {
        long id = Insert("""
            INSERT INTO files (id, path, size, mtime_ticks, added_utc)
            VALUES (MAX(IFNULL((SELECT MAX(id) FROM files), 0), IFNULL((SELECT last FROM file_ids WHERE k = 0), 0)) + 1, $p, $s, $m, $a)
            """,
            ("$p", file.Path), ("$s", file.Size), ("$m", file.LastWriteUtc.Ticks), ("$a", Stamp(_utcNow())));
        Exec("INSERT OR REPLACE INTO file_ids (k, last) VALUES (0, $id)", ("$id", id));
        return id;
    }

    /// <summary>The numbers of films and shows are never given twice either: the watchlist and a
    /// title's own picture and sound are kept by number, and a new film took a deleted one's.</summary>
    private long NewNumber(string table, int k)
    {
        long id = 1 + (long)Scalar($"SELECT MAX(IFNULL((SELECT MAX(id) FROM {table}), 0), IFNULL((SELECT last FROM file_ids WHERE k = $k), 0))", ("$k", k))!;
        Exec("INSERT OR REPLACE INTO file_ids (k, last) VALUES ($k, $id)", ("$k", k), ("$id", id));
        return id;
    }

    /// <summary>The same file under another name or in another folder: its resume point, watched
    /// state, track choices, subtitles and thumbnails stay. It belongs to no film or episode until
    /// it is linked again.</summary>
    public void MoveFile(string from, MediaFileInfo to)
    {
        if (FileByPath(from) is not { } file) return;
        Exec("UPDATE episodes SET file_id = NULL WHERE file_id = $id", ("$id", file.Id));
        Exec("UPDATE files SET path = $p, size = $s, mtime_ticks = $m, film_id = NULL, part = NULL WHERE id = $id",
            ("$id", file.Id), ("$p", to.Path), ("$s", to.Size), ("$m", to.LastWriteUtc.Ticks));
    }

    /// <summary>The file an episode plays now.</summary>
    public long? EpisodeFile(long episodeId) => Scalar("SELECT file_id FROM episodes WHERE id = $id", ("$id", episodeId)) as long?;

    /// <summary>The episodes a file is the file of.</summary>
    public IReadOnlyList<long> EpisodesOfFile(long fileId) => Query("SELECT id FROM episodes WHERE file_id = $f", r => r.GetInt64(0), ("$f", fileId));

    public void UpdateFile(MediaFileInfo file) =>
        Exec("UPDATE files SET size = $s, mtime_ticks = $m WHERE path = $p", ("$p", file.Path), ("$s", file.Size), ("$m", file.LastWriteUtc.Ticks));

    /// <summary>Forgets a file, its resume point and watched state, and its link to a film or
    /// episode.</summary>
    public bool RemoveFile(string path) => Exec("DELETE FROM files WHERE path = $p", ("$p", path)) > 0;

    public void LinkFilm(long fileId, long filmId, int? part) =>
        Exec("UPDATE files SET film_id = $f, part = $part WHERE id = $id", ("$id", fileId), ("$f", filmId), ("$part", part));

    public void LinkEpisode(long episodeId, long fileId) =>
        Exec("UPDATE episodes SET file_id = $f WHERE id = $id", ("$id", episodeId), ("$f", fileId));

    // ---- films, shows, seasons, episodes ----

    public long EnsureFilm(string title, int? year) =>
        Scalar("SELECT id FROM films WHERE title = $t COLLATE NOCASE AND IFNULL(year, 0) = IFNULL($y, 0)", ("$t", title), ("$y", year)) is long id
            ? id
            : Insert("INSERT INTO films (id, title, year, added_utc) VALUES ($id, $t, $y, $a)", ("$id", NewNumber("films", 1)), ("$t", title), ("$y", year), ("$a", Stamp(_utcNow())));

    public long? FindShow(string title, int? year) =>
        Scalar("SELECT id FROM shows WHERE title = $t COLLATE NOCASE AND IFNULL(year, 0) = IFNULL($y, 0)", ("$t", title), ("$y", year)) as long?;

    /// <summary>The files of a show's episodes.</summary>
    public IReadOnlyList<string> ShowFiles(long showId) =>
        Query("SELECT DISTINCT f.path FROM files f JOIN episodes e ON e.file_id = f.id JOIN seasons s ON s.id = e.season_id WHERE s.show_id = $s", r => r.GetString(0), ("$s", showId));

    /// <summary>The year its folder says; its details, play states and an Identify by hand stay.</summary>
    public void SetShowYear(long id, int? year)
    {
        if (Shows().FirstOrDefault(s => s.Id == id) is { } show) Rename(IdentifyPin.ShowKind, id, show.Title, show.Year, show.Title, year);
    }

    /// <summary>The name its files give now; its play states and an Identify by hand stay, details found by the old name go. No row may have that name yet.</summary>
    public void RenameShow(Show show, string title, int? year) => Rename(IdentifyPin.ShowKind, show.Id, show.Title, show.Year, title, year);

    /// <inheritdoc cref="RenameShow"/>
    public void RenameFilm(Film film, string title, int? year) => Rename(IdentifyPin.FilmKind, film.Id, film.Title, film.Year, title, year);

    private void Rename(string kind, long id, string title, int? year, string newTitle, int? newYear)
    {
        bool pinned = Pin(kind, title, year) is not null;
        // Details found by the wrong name are the wrong film's: looked up again, unless a person chose them.
        if (!pinned && !string.Equals(title, newTitle, StringComparison.OrdinalIgnoreCase))
        {
            if (kind == IdentifyPin.ShowKind) ClearShowMatch(id);
            else ClearFilmMatch(id);
        }
        if (pinned)
            Exec("UPDATE OR IGNORE media_identify SET title = $n, year = IFNULL($y, 0) WHERE kind = $k AND title = $t AND year = IFNULL($o, 0)",
                ("$n", newTitle), ("$y", newYear), ("$k", kind), ("$t", title), ("$o", year));
        Exec($"UPDATE {(kind == IdentifyPin.ShowKind ? "shows" : "films")} SET title = $n, year = $y WHERE id = $id", ("$n", newTitle), ("$y", newYear), ("$id", id));
    }

    public long? FindFilm(string title, int? year) =>
        Scalar("SELECT id FROM films WHERE title = $t COLLATE NOCASE AND IFNULL(year, 0) = IFNULL($y, 0)", ("$t", title), ("$y", year)) as long?;

    /// <summary>The episode has no file any more (a name read wrongly); PruneEmpty drops it unless another file takes it.</summary>
    public void UnlinkEpisode(long episodeId) => Exec("UPDATE episodes SET file_id = NULL WHERE id = $id", ("$id", episodeId));

    public void UnlinkFilm(long fileId) => Exec("UPDATE files SET film_id = NULL, part = NULL WHERE id = $id", ("$id", fileId));

    /// <summary>
    /// Which rules for names the library was last filed by (FilenameParser.Rules); 0 before they were
    /// counted. A side table like media_identify: an older Maru still opens media.db.
    /// </summary>
    public int ParsedBy()
    {
        Exec("CREATE TABLE IF NOT EXISTS parsed_by (id INTEGER PRIMARY KEY CHECK (id = 1), rules INTEGER NOT NULL)");
        return Convert.ToInt32(Scalar("SELECT rules FROM parsed_by WHERE id = 1") ?? 0, CultureInfo.InvariantCulture);
    }

    public void SetParsedBy(int rules)
    {
        ParsedBy();
        Exec("INSERT INTO parsed_by (id, rules) VALUES (1, $r) ON CONFLICT (id) DO UPDATE SET rules = excluded.rules", ("$r", rules));
    }

    public long EnsureShow(string title, int? year) =>
        FindShow(title, year) is { } id
            ? id
            : Insert("INSERT INTO shows (id, title, year, added_utc) VALUES ($id, $t, $y, $a)", ("$id", NewNumber("shows", 2)), ("$t", title), ("$y", year), ("$a", Stamp(_utcNow())));

    public long EnsureSeason(long showId, int number) =>
        Scalar("SELECT id FROM seasons WHERE show_id = $s AND number = $n", ("$s", showId), ("$n", number)) is long id
            ? id
            : Insert("INSERT INTO seasons (show_id, number) VALUES ($s, $n)", ("$s", showId), ("$n", number));

    /// <summary>The episode row, made if needed (with its season). A title from the file name fills
    /// an empty title only.</summary>
    public long EnsureEpisode(long showId, int season, int number, string? title = null)
    {
        long seasonId = EnsureSeason(showId, season);
        if (Scalar("SELECT id FROM episodes WHERE season_id = $s AND number = $n", ("$s", seasonId), ("$n", number)) is long id)
        {
            if (title is not null) Exec("UPDATE episodes SET title = $t WHERE id = $id AND title IS NULL", ("$id", id), ("$t", title));
            return id;
        }
        return Insert("INSERT INTO episodes (season_id, number, title) VALUES ($s, $n, $t)", ("$s", seasonId), ("$n", number), ("$t", title));
    }

    private string? _extrasColumns;

    /// <summary>The media_extras columns in the order Extras reads them; NULL for a late column this
    /// file has not got yet (a reader before migration).</summary>
    private string ExtrasColumns => _extrasColumns ??= "x.runtime_minutes, x.certification, x.cast_names, x.collection_id, x.collection_name, x.checked_utc, "
        + string.Join(", ", LateExtrasColumns.Select(c => !_readOnly || HasExtrasColumn(c.Column) ? "x." + c.Column : "NULL AS " + c.Column));

    /// <summary>
    /// Where the file's contents stand, for a reader that keeps what it read: it moves with every
    /// row this connection writes (SQLite's total_changes) and every commit by any other
    /// connection, another process's included (PRAGMA data_version). The same stamp twice: nothing
    /// in the library changed in between.
    /// </summary>
    public MediaChangeStamp ChangeStamp() => new(
        Convert.ToInt64(Scalar("PRAGMA data_version"), CultureInfo.InvariantCulture),
        Convert.ToInt64(Scalar("SELECT total_changes()"), CultureInfo.InvariantCulture));

    public IReadOnlyList<Film> Films() =>
        Query($"""
              SELECT f.id, f.title, f.year, f.tmdb_id, f.overview, f.poster, f.fanart, f.match_checked_utc, f.added_utc, f.genres, {ExtrasColumns}
              FROM films f LEFT JOIN media_extras x ON x.kind = 'film' AND x.item_id = f.id
              ORDER BY f.title COLLATE NOCASE, f.year
              """,
            r => new Film(r.GetInt64(0), r.GetString(1), Int(r, 2), Int(r, 3), Str(r, 4), Str(r, 5), Str(r, 6), Time(r, 7), Time(r, 8)!.Value)
            { Genres = Genres(r, 9), Extras = Extras(r, 10) });

    public IReadOnlyList<Show> Shows() =>
        Query($"""
              SELECT s.id, s.title, s.year, s.tmdb_id, s.overview, s.poster, s.fanart, s.match_checked_utc, s.added_utc, s.genres, {ExtrasColumns}
              FROM shows s LEFT JOIN media_extras x ON x.kind = 'show' AND x.item_id = s.id
              ORDER BY s.title COLLATE NOCASE, s.year
              """,
            r => new Show(r.GetInt64(0), r.GetString(1), Int(r, 2), Int(r, 3), Str(r, 4), Str(r, 5), Str(r, 6), Time(r, 7), Time(r, 8)!.Value)
            { Genres = Genres(r, 9), Extras = Extras(r, 10) });

    /// <summary>The nine media_extras columns from <paramref name="at"/> on (all null for an item
    /// never asked about).</summary>
    private static MediaExtras Extras(SqliteDataReader r, int at) => new(
        Int(r, at), Couch.Core.Browse.AgeRating.Decode(Str(r, at + 1)), Dbl(r, at + 8),
        Str(r, at + 2) is { Length: > 0 } cast ? cast.Split(GenreSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [],
        Int(r, at + 3), Str(r, at + 4), Time(r, at + 5), Text(r, at + 6), Text(r, at + 7));

    /// <summary>A text column where "" means something other than NULL (asked, and there is none).</summary>
    private static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    public void SetFilmExtras(long id, MediaExtras extras) => SetExtras("film", id, extras);

    public void SetShowExtras(long id, MediaExtras extras) => SetExtras("show", id, extras);

    /// <summary>The IMDb ids of every film and show that has one.</summary>
    public IReadOnlyList<string> ImdbIds() =>
        Query("SELECT DISTINCT imdb_id FROM media_extras WHERE imdb_id <> ''", r => r.GetString(0));

    /// <summary>
    /// Puts IMDb's scores on the films and shows with these ids (null: IMDb has none) and says how
    /// many rows really changed. An id not in <paramref name="scores"/> keeps the score it has.
    /// </summary>
    public int SetImdbRatings(IReadOnlyDictionary<string, double?> scores)
    {
        var differ = Query("SELECT kind, item_id, imdb_id, imdb_rating FROM media_extras WHERE imdb_id <> ''",
                r => (Kind: r.GetString(0), Id: r.GetInt64(1), Imdb: r.GetString(2), Now: Dbl(r, 3)))
            .Where(x => scores.TryGetValue(x.Imdb, out var score) && score != x.Now).ToList();
        foreach (var x in differ)
            Exec("UPDATE media_extras SET imdb_rating = $r WHERE kind = $k AND item_id = $id", ("$r", scores[x.Imdb]), ("$k", x.Kind), ("$id", x.Id));
        return differ.Count;
    }

    // The rating column held TMDB's score until scores came from IMDb. It is left in the table
    // (an older Maru still reads it) but no longer written. A record asked for again keeps the
    // score it has while its IMDb id is the same.
    private void SetExtras(string kind, long id, MediaExtras e) =>
        Exec("""
             INSERT INTO media_extras (kind, item_id, runtime_minutes, certification, cast_names, collection_id, collection_name, checked_utc, logo_url, imdb_id, imdb_rating)
             VALUES ($k, $id, $rt, $c, $cast, $cid, $cname, $t, $logo, $imdb, $r)
             ON CONFLICT (kind, item_id) DO UPDATE SET
               runtime_minutes = excluded.runtime_minutes, certification = excluded.certification,
               cast_names = excluded.cast_names, collection_id = excluded.collection_id, collection_name = excluded.collection_name,
               checked_utc = excluded.checked_utc, logo_url = excluded.logo_url,
               imdb_rating = COALESCE(excluded.imdb_rating, CASE WHEN media_extras.imdb_id = excluded.imdb_id THEN media_extras.imdb_rating END),
               imdb_id = excluded.imdb_id
             """,
            ("$k", kind), ("$id", id), ("$rt", e.RuntimeMinutes), ("$c", e.Certification?.Encode()), ("$r", e.Rating),
            ("$cast", e.CastNames.Count > 0 ? string.Join(GenreSeparator, e.CastNames) : null), ("$cid", e.CollectionId), ("$cname", e.CollectionName),
            ("$t", Stamp(e.CheckedUtc ?? _utcNow())), ("$logo", e.LogoUrl), ("$imdb", e.ImdbId));

    private const char GenreSeparator = '\n';

    private static IReadOnlyList<string> Genres(SqliteDataReader r, int i) =>
        Str(r, i) is { Length: > 0 } text ? text.Split(GenreSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];

    public IReadOnlyList<Season> Seasons(long showId) =>
        Query("SELECT id, show_id, number, poster FROM seasons WHERE show_id = $s ORDER BY number",
            r => new Season(r.GetInt64(0), r.GetInt64(1), r.GetInt32(2), Str(r, 3)), ("$s", showId));

    public IReadOnlyList<Episode> Episodes(long showId) =>
        Query("""
              SELECT e.id, s.show_id, s.id, s.number, e.number, e.title, e.overview, e.thumb, e.aired, e.file_id
              FROM episodes e JOIN seasons s ON s.id = e.season_id
              WHERE s.show_id = $s ORDER BY s.number, e.number
              """,
            r => new Episode(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(4), Str(r, 5), Str(r, 6), Str(r, 7),
                Str(r, 8) is { } d ? DateOnly.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null, Long(r, 9)),
            ("$s", showId));

    public void SetFilmDetails(long id, MediaDetails d) => SetDetails("films", id, d);

    public void SetShowDetails(long id, MediaDetails d) => SetDetails("shows", id, d);

    private void SetDetails(string table, long id, MediaDetails d) =>
        Exec($"""
              UPDATE {table} SET
                tmdb_id = IFNULL($tmdb, tmdb_id), overview = IFNULL($o, overview),
                poster = IFNULL($p, poster), fanart = IFNULL($f, fanart), genres = IFNULL($g, genres)
              WHERE id = $id
              """,
            ("$id", id), ("$tmdb", d.TmdbId), ("$o", d.Overview), ("$p", d.Poster), ("$f", d.Fanart),
            ("$g", d.Genres is { Count: > 0 } g ? string.Join(GenreSeparator, g) : null));

    public void SetSeasonPoster(long seasonId, string poster) =>
        Exec("UPDATE seasons SET poster = $p WHERE id = $id", ("$id", seasonId), ("$p", poster));

    public void SetEpisodeDetails(long id, EpisodeDetails d) =>
        Exec("""
             UPDATE episodes SET
               title = IFNULL($t, title), overview = IFNULL($o, overview),
               thumb = IFNULL($th, thumb), aired = IFNULL($a, aired)
             WHERE id = $id
             """,
            ("$id", id), ("$t", d.Title), ("$o", d.Overview), ("$th", d.Thumb), ("$a", d.Aired?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

    /// <summary>Records that an online lookup was tried, so a title that is not found is not looked
    /// up on every scan.</summary>
    public void MarkFilmChecked(long id) => Exec("UPDATE films SET match_checked_utc = $t WHERE id = $id", ("$id", id), ("$t", Stamp(_utcNow())));

    public void MarkShowChecked(long id) => Exec("UPDATE shows SET match_checked_utc = $t WHERE id = $id", ("$id", id), ("$t", Stamp(_utcNow())));

    /// <summary>Drops films and episodes with no file left, then empty seasons and shows. Returns
    /// rows removed.</summary>
    public int PruneEmpty()
    {
        int removed = Exec("DELETE FROM films WHERE id NOT IN (SELECT film_id FROM files WHERE film_id IS NOT NULL)")
            + Exec("DELETE FROM episodes WHERE file_id IS NULL")
            + Exec("DELETE FROM seasons WHERE id NOT IN (SELECT season_id FROM episodes)")
            + Exec("DELETE FROM shows WHERE id NOT IN (SELECT show_id FROM seasons)");
        // Their extras go with them (not counted: they are not library rows).
        Exec("DELETE FROM media_extras WHERE (kind = 'film' AND item_id NOT IN (SELECT id FROM films)) OR (kind = 'show' AND item_id NOT IN (SELECT id FROM shows))");
        // So does their place on the watchlist.
        EnsureWatchlist();
        Exec("DELETE FROM watchlist WHERE (kind = 'film' AND item_id NOT IN (SELECT id FROM films)) OR (kind = 'show' AND item_id NOT IN (SELECT id FROM shows))");
        return removed;
    }

    // ---- resume and watched ----

    /// <summary>Every file's play state in one read (the films list); a file without a row is
    /// <see cref="PlayState.None"/>.</summary>
    public IReadOnlyDictionary<long, PlayState> PlayStates() =>
        Query("SELECT file_id, resume_seconds, duration_seconds, play_count, last_played_utc FROM playstate",
            r => (Id: r.GetInt64(0), State: new PlayState(Dbl(r, 1), Dbl(r, 2), r.GetInt32(3), Time(r, 4)))).ToDictionary(x => x.Id, x => x.State);

    public PlayState GetPlayState(long fileId) =>
        Query("SELECT resume_seconds, duration_seconds, play_count, last_played_utc FROM playstate WHERE file_id = $f",
            r => new PlayState(Dbl(r, 0), Dbl(r, 1), r.GetInt32(2), Time(r, 3)), ("$f", fileId)).FirstOrDefault() ?? PlayState.None;

    /// <summary>
    /// Marks files watched or unwatched by hand (a film's parts, an episode, a whole season), in
    /// one transaction. Watched clears the resume point and keeps the play count (at least 1);
    /// unwatched clears both. Last played is left as it was. Returns the files changed.
    /// </summary>
    public int SetWatched(IEnumerable<long> fileIds, bool watched, DateTime nowUtc)
    {
        var ids = fileIds.Distinct().ToList();
        if (ids.Count == 0) return 0;
        bool own = _tx is null;
        var batch = own ? BeginBatch() : null;
        try
        {
            int n = 0;
            foreach (var id in ids)
            {
                if (FileById(id) is null) continue;
                var before = GetPlayState(id);
                SavePlayState(id, watched ? Playback.PlaybackRules.MarkWatched(before, nowUtc) : Playback.PlaybackRules.MarkUnwatched(before));
                n++;
            }
            batch?.Commit();
            _log.Line($"media: marked {n} file(s) {(watched ? "watched" : "unwatched")} by hand");
            return n;
        }
        finally { batch?.Dispose(); }
    }

    public void SavePlayState(long fileId, PlayState state) =>
        Exec("""
             INSERT INTO playstate (file_id, resume_seconds, duration_seconds, play_count, last_played_utc)
             VALUES ($f, $r, $d, $c, $l)
             ON CONFLICT (file_id) DO UPDATE SET
               resume_seconds = excluded.resume_seconds, duration_seconds = excluded.duration_seconds,
               play_count = excluded.play_count, last_played_utc = excluded.last_played_utc
             """,
            ("$f", fileId), ("$r", state.ResumeSeconds), ("$d", state.DurationSeconds), ("$c", state.PlayCount),
            ("$l", state.LastPlayedUtc is { } t ? Stamp(t) : null));

    // ---- plumbing ----

    private static MediaFile ReadFile(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetInt64(2), new DateTime(r.GetInt64(3), DateTimeKind.Utc), Long(r, 4), Int(r, 5), Time(r, 6)!.Value);

    private static string Stamp(DateTime t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTime? Time(SqliteDataReader r, int i) =>
        r.IsDBNull(i) ? null : DateTime.Parse(r.GetString(i), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static int? Int(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
    private static long? Long(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    private static double? Dbl(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDouble(i);

    private SqliteCommand Command(string sql, SqliteTransaction? tx, (string Name, object? Value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx ?? _tx;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private int Exec(string sql, params (string, object?)[] args) => Exec(sql, null, args);

    private int Exec(string sql, SqliteTransaction? tx, params (string, object?)[] args)
    {
        using var cmd = Command(sql, tx, args);
        return cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql, null, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    private long Insert(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql + " RETURNING id", null, args);
        return (long)cmd.ExecuteScalar()!;
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string, object?)[] args)
    {
        using var cmd = Command(sql, null, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(read(r));
        return list;
    }
}

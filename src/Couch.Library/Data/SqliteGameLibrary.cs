using System.Globalization;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Library.Games;
using Couch.Library.Import;
using Microsoft.Data.Sqlite;
using Serilog;

namespace Couch.Library.Data;

/// <summary>
/// The library in SQLite, normally %LOCALAPPDATA%\Maru\library.db (see <see cref="DefaultPath"/>).
/// The schema version is SQLite's user_version; <see cref="Migrations"/> lists the steps
/// from each version to the next and they run, in one transaction each, when the file is
/// opened. A file written by a newer Couch is refused rather than changed.
/// <para>
/// Side tables (<see cref="SideTables"/>): what came after schema 2 (the store's details, the
/// person's collections) lives in tables of its own, made with CREATE TABLE IF NOT EXISTS and
/// never counted in user_version. An older Maru opens the same file as before (it reads only
/// the tables it knows and refuses nothing), so going back a version, or running the installed
/// build beside a newer one, never loses the library; the newer build finds its side tables
/// where it left them.
/// </para>
/// </summary>
public sealed class SqliteGameLibrary : IGameLibrary, IGameCollections, IGameEdits, IPlayHistory
{
    public const string FileName = "library.db";

    /// <summary>Migrations[n] takes the schema from version n to n + 1. Append only; never edit a shipped step.</summary>
    public static readonly IReadOnlyList<string> Migrations =
    [
        """
        CREATE TABLE games (
            id             TEXT PRIMARY KEY,
            store          TEXT NOT NULL,
            store_id       TEXT NOT NULL,
            name           TEXT NOT NULL,
            install_dir    TEXT,
            executable     TEXT,
            launch_uri     TEXT,
            launch_exe     TEXT,
            launch_args    TEXT NOT NULL DEFAULT '',
            launch_workdir TEXT,
            cover          TEXT,
            hero           TEXT,
            logo           TEXT,
            icon           TEXT,
            header         TEXT,
            installed      INTEGER NOT NULL DEFAULT 1,
            experimental   INTEGER NOT NULL DEFAULT 0,
            play_seconds   INTEGER NOT NULL DEFAULT 0,
            last_played    TEXT,
            added          TEXT NOT NULL,
            hidden         INTEGER NOT NULL DEFAULT 0,
            favourite      INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE plays (
            id       INTEGER PRIMARY KEY AUTOINCREMENT,
            game_id  TEXT NOT NULL,
            started  TEXT NOT NULL,
            seconds  INTEGER NOT NULL
        );
        CREATE INDEX plays_by_game ON plays (game_id, started);
        """,
        // 1 -> 2: what the store itself reports (Steam's localconfig.vdf, GOG Galaxy), kept
        // apart from Couch's own sessions; genres one per line.
        """
        ALTER TABLE games ADD COLUMN store_play_seconds INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE games ADD COLUMN genres TEXT;
        """,
    ];

    public static int CurrentVersion => Migrations.Count;

    /// <summary>
    /// Run on every open, after the migrations. Append only; every statement must be safe to run
    /// again (IF NOT EXISTS) and must not change a table an older Maru reads.
    /// </summary>
    public static readonly IReadOnlyList<string> SideTables =
    [
        // The store's details (Game.Info): synopsis, developer, publisher, release, age rating
        // ("PEGI|16"), screenshots one per line.
        """
        CREATE TABLE IF NOT EXISTS game_info (
            game_id      TEXT PRIMARY KEY,
            description  TEXT,
            developer    TEXT,
            publisher    TEXT,
            released     TEXT,
            release_year INTEGER,
            age_rating   TEXT,
            screenshots  TEXT
        );
        """,
        // The person's collections and the games in them.
        """
        CREATE TABLE IF NOT EXISTS collections (
            id       INTEGER PRIMARY KEY AUTOINCREMENT,
            name     TEXT NOT NULL,
            created  TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS collection_games (
            collection_id INTEGER NOT NULL,
            game_id       TEXT NOT NULL,
            added         TEXT NOT NULL,
            PRIMARY KEY (collection_id, game_id)
        );
        """,
        // The person's edits (Edit game, P4): each column null = automatic. Applied when the
        // library is read; the games table keeps what the stores said, so a scan never meets them.
        """
        CREATE TABLE IF NOT EXISTS game_overrides (
            game_id      TEXT PRIMARY KEY,
            name         TEXT,
            cover        TEXT,
            hero         TEXT,
            logo         TEXT,
            executable   TEXT,
            arguments    TEXT,
            working_dir  TEXT,
            changed      TEXT
        );
        """,
    ];

    /// <summary>The games with their side details and edits (LEFT JOIN: a game without any reads as before).</summary>
    private const string SelectGames = """
        SELECT g.*, i.description AS info_description, i.developer AS info_developer, i.publisher AS info_publisher,
               i.released AS info_released, i.release_year AS info_release_year, i.age_rating AS info_age_rating,
               i.screenshots AS info_screenshots, i.categories AS info_categories,
               o.game_id AS o_game, o.name AS o_name, o.cover AS o_cover, o.hero AS o_hero, o.logo AS o_logo,
               o.executable AS o_executable, o.arguments AS o_arguments, o.working_dir AS o_working_dir
        FROM games g LEFT JOIN game_info i ON i.game_id = g.id LEFT JOIN game_overrides o ON o.game_id = g.id
        """;

    private readonly string _connectionString;
    private readonly ILogger _log;

    public SqliteGameLibrary(string databasePath, ILogger log)
    {
        DatabasePath = databasePath;
        _log = log;
        if (Path.GetDirectoryName(databasePath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        // No pooling: the file is closed after every call, so nothing holds it open.
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        Migrate();
    }

    public static string DefaultPath(IAppPaths paths) => Path.Combine(paths.DataDirectory, FileName);

    public string DatabasePath { get; }

    public int SchemaVersion
    {
        get
        {
            using var c = Open();
            return Version(c);
        }
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    private static int Version(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private void Migrate()
    {
        using var c = Open();
        int version = Version(c);
        if (version > CurrentVersion)
            throw new InvalidOperationException($"{DatabasePath} has schema version {version}, newer than this Maru knows ({CurrentVersion}); it was left untouched");
        while (version < CurrentVersion)
        {
            using var tx = c.BeginTransaction();
            // Read again under the write lock: the agent's library command or a second shell may
            // have run this step since the version was read, and running it twice throws
            // ("table already exists").
            int now;
            using (var check = c.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "PRAGMA user_version";
                now = Convert.ToInt32(check.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            if (now != version)
            {
                tx.Rollback();
                if (now > CurrentVersion)
                    throw new InvalidOperationException($"{DatabasePath} has schema version {now}, newer than this Maru knows ({CurrentVersion}); it was left untouched");
                version = now;
                continue;
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = Migrations[version] + $"\nPRAGMA user_version = {version + 1};";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            _log.Line($"library: {DatabasePath} schema {version} -> {version + 1}");
            version++;
        }
        foreach (var side in SideTables)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = side;
            cmd.ExecuteNonQuery();
        }
        // Columns added to a side table after it shipped: added when missing (an older Maru
        // reads game_info by column name, so one more column changes nothing for it).
        foreach (var (table, column, type) in SideColumns)
        {
            bool has;
            using (var check = c.CreateCommand())
            {
                check.CommandText = $"SELECT count(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
                has = Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
            }
            if (has) continue;
            using var add = c.CreateCommand();
            add.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type}";
            try { add.ExecuteNonQuery(); }
            catch (SqliteException ex) when (ex.Message.Contains("duplicate column", StringComparison.OrdinalIgnoreCase)) { /* another process added it meanwhile */ }
            _log.Line($"library: {DatabasePath}: {table}.{column} added");
        }
    }

    /// <summary>
    /// Columns added to side tables later (table, column, type), each added once when missing.
    /// Append only. game_info.categories: the Steam store's categories, one per line (Couch co-op);
    /// null never asked, empty asked and none given.
    /// </summary>
    public static readonly IReadOnlyList<(string Table, string Column, string Type)> SideColumns =
    [
        ("game_info", "categories", "TEXT"),
    ];

    // ---- reading ----

    /// <summary>Every game as the screens show it: the person's edits applied.</summary>
    public IReadOnlyList<Game> All() => [.. ReadAll(edited: true).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];

    public Game? Find(string id) => ReadOne(id, edited: true);

    /// <summary>Every game as the stores and online details left it, without the person's edits (what a scan merges with).</summary>
    public IReadOnlyList<Game> AllAutomatic() => ReadAll(edited: false);

    /// <summary>One game without the person's edits.</summary>
    public Game? FindAutomatic(string id) => ReadOne(id, edited: false);

    private List<Game> ReadAll(bool edited)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = SelectGames + " ORDER BY g.name COLLATE NOCASE";
        return ReadGames(cmd, edited);
    }

    private Game? ReadOne(string id, bool edited)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = SelectGames + " WHERE g.id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return ReadGames(cmd, edited).FirstOrDefault();
    }

    public IReadOnlyList<PlaySession> Sessions(string id, int max = 50)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT started, seconds FROM plays WHERE game_id = $id ORDER BY started DESC LIMIT $max";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$max", max);
        using var r = cmd.ExecuteReader();
        var list = new List<PlaySession>();
        while (r.Read()) list.Add(new PlaySession(id, ParseDate(r.GetString(0)), TimeSpan.FromSeconds(r.GetInt64(1))));
        return list;
    }

    /// <summary>Every play session, oldest first (the play stats).</summary>
    public IReadOnlyList<PlaySession> AllSessions()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT game_id, started, seconds FROM plays ORDER BY started";
        using var r = cmd.ExecuteReader();
        var list = new List<PlaySession>();
        while (r.Read()) list.Add(new PlaySession(r.GetString(0), ParseDate(r.GetString(1)), TimeSpan.FromSeconds(r.GetInt64(2))));
        return list;
    }

    private static List<Game> ReadGames(SqliteCommand cmd, bool edited = true)
    {
        using var r = cmd.ExecuteReader();
        var list = new List<Game>();
        string? S(string col) => r.IsDBNull(r.GetOrdinal(col)) ? null : r.GetString(r.GetOrdinal(col));
        long L(string col) => r.GetInt64(r.GetOrdinal(col));
        while (r.Read())
        {
            if (!Enum.TryParse<GameStore>(S("store"), ignoreCase: true, out var store)) store = GameStore.Manual;
            var game = new Game
            {
                Id = S("id")!,
                Store = store,
                StoreId = S("store_id")!,
                Name = S("name")!,
                InstallDirectory = S("install_dir"),
                Executable = S("executable"),
                Launch = new LaunchTarget(S("launch_uri"), S("launch_exe"), S("launch_args") ?? "", S("launch_workdir")),
                Artwork = new GameArtwork(S("cover"), S("hero"), S("logo"), S("icon"), S("header")),
                Installed = L("installed") != 0,
                Experimental = L("experimental") != 0,
                PlayTime = TimeSpan.FromSeconds(L("play_seconds")),
                StorePlayTime = TimeSpan.FromSeconds(L("store_play_seconds")),
                Genres = SplitGenres(S("genres")),
                LastPlayedUtc = S("last_played") is { } lp ? ParseDate(lp) : null,
                AddedUtc = ParseDate(S("added")!),
                // hidden: 1 hidden by the person, -1 an app the person chose to show anyway, 0 neither.
                Hidden = L("hidden") > 0,
                ShownAnyway = L("hidden") < 0,
                Favourite = L("favourite") != 0,
                Info = new GameInfo
                {
                    Description = S("info_description"),
                    Developer = S("info_developer"),
                    Publisher = S("info_publisher"),
                    Released = S("info_released") is { } rel && DateOnly.TryParseExact(rel, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
                    ReleaseYear = r.IsDBNull(r.GetOrdinal("info_release_year")) ? null : (int)L("info_release_year"),
                    AgeRating = Couch.Core.Browse.AgeRating.Decode(S("info_age_rating")),
                    Screenshots = SplitGenres(S("info_screenshots")),
                    Categories = S("info_categories") is { } cats ? SplitGenres(cats) : null,
                },
            };
            if (edited && S("o_game") is not null) game = ReadOverride(S).ApplyTo(game);
            list.Add(game);
        }
        return list;
    }

    private static GameOverride ReadOverride(Func<string, string?> s) => new()
    {
        Name = s("o_name"), Cover = s("o_cover"), Hero = s("o_hero"), Logo = s("o_logo"),
        Executable = s("o_executable"), Arguments = s("o_arguments"), WorkingDirectory = s("o_working_dir"),
    };

    // ---- the person's edits (P4) ----

    public GameOverride? EditsOf(string gameId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name AS o_name, cover AS o_cover, hero AS o_hero, logo AS o_logo, executable AS o_executable, arguments AS o_arguments, working_dir AS o_working_dir FROM game_overrides WHERE game_id = $id";
        cmd.Parameters.AddWithValue("$id", gameId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        string? S(string col) => r.IsDBNull(r.GetOrdinal(col)) ? null : r.GetString(r.GetOrdinal(col));
        var o = ReadOverride(S).Normalized();
        return o.IsEmpty ? null : o;
    }

    public void SaveEdits(string gameId, GameOverride edits, DateTime nowUtc)
    {
        var o = edits.Normalized();
        if (o.IsEmpty) { ResetEdits(gameId); return; }
        var before = EditsOf(gameId);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO game_overrides (game_id, name, cover, hero, logo, executable, arguments, working_dir, changed)
            VALUES ($id, $name, $cover, $hero, $logo, $exe, $args, $wd, $t)
            ON CONFLICT (game_id) DO UPDATE SET
                name = excluded.name, cover = excluded.cover, hero = excluded.hero, logo = excluded.logo,
                executable = excluded.executable, arguments = excluded.arguments, working_dir = excluded.working_dir, changed = excluded.changed
            """;
        void P(string name, object? value) => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        P("$id", gameId);
        P("$name", o.Name);
        P("$cover", o.Cover);
        P("$hero", o.Hero);
        P("$logo", o.Logo);
        P("$exe", o.Executable);
        P("$args", o.Arguments);
        P("$wd", o.WorkingDirectory);
        P("$t", FormatDate(nowUtc));
        cmd.ExecuteNonQuery();
        _log.Line($"library: {gameId} edited by hand: was {before?.ToString() ?? "automatic"}; now {o}");
    }

    public void ResetEdits(string gameId)
    {
        var before = EditsOf(gameId);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM game_overrides WHERE game_id = $id";
        cmd.Parameters.AddWithValue("$id", gameId);
        if (cmd.ExecuteNonQuery() > 0) _log.Line($"library: {gameId} reset to automatic (was {before})");
    }

    public bool RemoveManual(string gameId)
    {
        var game = FindAutomatic(gameId);
        if (game is null) return false;
        if (game.Store != GameStore.Manual)
        {
            _log.Warn($"library: {gameId} not removed: only games added by hand can be removed ({game.Store} lists it)");
            return false;
        }
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var sql in new[]
                 {
                     "DELETE FROM games WHERE id = $id", "DELETE FROM game_overrides WHERE game_id = $id",
                     "DELETE FROM game_info WHERE game_id = $id", "DELETE FROM collection_games WHERE game_id = $id",
                 })
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$id", gameId);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        _log.Line($"library: {gameId} ({game.Name}, added by hand) removed");
        return true;
    }

    // ---- writing ----

    /// <summary>
    /// Saves a game. One read with the person's edits applied (from <see cref="Find"/>) and changed
    /// by someone who does not know them (the online details, an import) is saved with the store's
    /// own values where the edits are, so an edit never becomes the "automatic" value.
    /// </summary>
    public void Save(Game game)
    {
        if (EditsOf(game.Id) is { } edits && FindAutomatic(game.Id) is { } raw) game = edits.Unapply(game, raw);
        using var c = Open();
        Upsert(c, null, game with { Edits = null });
    }

    public LibraryMergeSummary Merge(IReadOnlyList<ImportResult> results, DateTime nowUtc)
    {
        // Merged with what the stores said before, never the edits (those stay in game_overrides).
        // A game whose drive or share is missing (unplugged, asleep, offline) is kept as it was:
        // the scan could not look, which is not the same as "uninstalled".
        var roots = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Reachable(string dir)
        {
            string? root = Path.GetPathRoot(dir);
            if (string.IsNullOrEmpty(root)) return true;
            if (!roots.TryGetValue(root, out bool there))
            {
                there = Directory.Exists(root);
                roots[root] = there;
                if (!there) _log.Line($"library: {root} cannot be reached; games saved there are kept as they are");
            }
            return there;
        }
        var (changed, summary) = LibraryMerge.Apply(AllAutomatic(), results, nowUtc, Reachable);
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var g in changed) Upsert(c, tx, g, merging: true);
        tx.Commit();
        _log.Line($"library: merged a scan into {DatabasePath}: {summary}");
        return summary;
    }

    public void RecordPlay(string id, DateTime startedUtc, TimeSpan duration)
    {
        long seconds = (long)Math.Max(0, duration.TotalSeconds);
        using var c = Open();
        using var tx = c.BeginTransaction();
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE games SET play_seconds = play_seconds + $s,
                    last_played = CASE WHEN last_played IS NULL OR last_played < $t THEN $t ELSE last_played END
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$s", seconds);
            cmd.Parameters.AddWithValue("$t", FormatDate(startedUtc));
            cmd.Parameters.AddWithValue("$id", id);
            if (cmd.ExecuteNonQuery() == 0)
            {
                _log.Warn($"library: play of {id} not recorded: no such game");
                return;
            }
        }
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO plays (game_id, started, seconds) VALUES ($id, $t, $s)";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$t", FormatDate(startedUtc));
            cmd.Parameters.AddWithValue("$s", seconds);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        _log.Line($"library: {id} played {TimeSpan.FromSeconds(seconds):hh\\:mm\\:ss} from {startedUtc:yyyy-MM-dd HH:mm:ss} UTC");
    }

    /// <summary>
    /// Hide, or show again. Showing software (which Maru hides by itself) saves -1, "shown anyway";
    /// a game shown again saves 0 as it always did, so for games the file means what it meant before.
    /// </summary>
    public void SetHidden(string id, bool hidden)
    {
        long value = hidden ? 1 : Find(id) is { IsSoftware: true } ? -1 : 0;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE games SET hidden = $v WHERE id = $id";
        cmd.Parameters.AddWithValue("$v", value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void SetFavourite(string id, bool favourite) => SetFlag(id, "favourite", favourite);

    private void SetFlag(string id, string column, bool value)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"UPDATE games SET {column} = $v WHERE id = $id"; // column is one of two constants
        cmd.Parameters.AddWithValue("$v", value ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <param name="merging">
    /// From a scan, whose picture of the library was read a moment before (and looking for a sleeping
    /// share takes seconds): what the person did meanwhile (a play, a favourite, hiding) stays as the
    /// file has it, and only the store's own columns are written.
    /// </param>
    private static void Upsert(SqliteConnection c, SqliteTransaction? tx, Game g, bool merging = false)
    {
        string persons = merging
            ? "last_played = CASE WHEN games.last_played IS NULL OR excluded.last_played > games.last_played THEN excluded.last_played ELSE games.last_played END,"
            : "play_seconds = excluded.play_seconds, last_played = excluded.last_played, added = excluded.added, hidden = excluded.hidden, favourite = excluded.favourite,";
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            INSERT INTO games (id, store, store_id, name, install_dir, executable, launch_uri, launch_exe, launch_args,
                launch_workdir, cover, hero, logo, icon, header, installed, experimental, play_seconds, last_played, added, hidden, favourite,
                store_play_seconds, genres)
            VALUES ($id, $store, $store_id, $name, $install_dir, $executable, $launch_uri, $launch_exe, $launch_args,
                $launch_workdir, $cover, $hero, $logo, $icon, $header, $installed, $experimental, $play_seconds, $last_played, $added, $hidden, $favourite,
                $store_play_seconds, $genres)
            ON CONFLICT (id) DO UPDATE SET
                store = excluded.store, store_id = excluded.store_id, name = excluded.name, install_dir = excluded.install_dir,
                executable = excluded.executable, launch_uri = excluded.launch_uri, launch_exe = excluded.launch_exe,
                launch_args = excluded.launch_args, launch_workdir = excluded.launch_workdir, cover = excluded.cover,
                hero = excluded.hero, logo = excluded.logo, icon = excluded.icon, header = excluded.header,
                installed = excluded.installed, experimental = excluded.experimental, {persons}
                store_play_seconds = excluded.store_play_seconds, genres = excluded.genres
            """;
        void P(string name, object? value) => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        P("$id", g.Id);
        P("$store", g.Store.ToString());
        P("$store_id", g.StoreId);
        P("$name", g.Name);
        P("$install_dir", g.InstallDirectory);
        P("$executable", g.Executable);
        P("$launch_uri", g.Launch.Uri);
        P("$launch_exe", g.Launch.Executable);
        P("$launch_args", g.Launch.Arguments);
        P("$launch_workdir", g.Launch.WorkingDirectory);
        P("$cover", g.Artwork.Cover);
        P("$hero", g.Artwork.Hero);
        P("$logo", g.Artwork.Logo);
        P("$icon", g.Artwork.Icon);
        P("$header", g.Artwork.Header);
        P("$installed", g.Installed ? 1 : 0);
        P("$experimental", g.Experimental ? 1 : 0);
        P("$play_seconds", (long)g.PlayTime.TotalSeconds);
        P("$last_played", g.LastPlayedUtc is { } lp ? FormatDate(lp) : null);
        P("$added", FormatDate(g.AddedUtc));
        P("$hidden", g.Hidden ? 1 : g.ShownAnyway ? -1 : 0);
        P("$favourite", g.Favourite ? 1 : 0);
        P("$store_play_seconds", (long)g.StorePlayTime.TotalSeconds);
        P("$genres", g.Genres.Count == 0 ? null : string.Join(GenreSeparator, g.Genres));
        cmd.ExecuteNonQuery();
        if (!g.Info.IsEmpty) UpsertInfo(c, tx, g.Id, g.Info);
    }

    /// <summary>The store's details in their side table. A game with none keeps whatever row it had.</summary>
    private static void UpsertInfo(SqliteConnection c, SqliteTransaction? tx, string id, GameInfo info)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO game_info (game_id, description, developer, publisher, released, release_year, age_rating, screenshots, categories)
            VALUES ($id, $description, $developer, $publisher, $released, $release_year, $age_rating, $screenshots, $categories)
            ON CONFLICT (game_id) DO UPDATE SET
                description = excluded.description, developer = excluded.developer, publisher = excluded.publisher,
                released = excluded.released, release_year = excluded.release_year, age_rating = excluded.age_rating,
                screenshots = excluded.screenshots, categories = IFNULL(excluded.categories, game_info.categories)
            """;
        void P(string name, object? value) => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        P("$id", id);
        P("$description", info.Description);
        P("$developer", info.Developer);
        P("$publisher", info.Publisher);
        P("$released", info.Released?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        P("$release_year", info.ReleaseYear ?? info.Released?.Year);
        P("$age_rating", info.AgeRating?.Encode());
        P("$screenshots", info.Screenshots.Count == 0 ? null : string.Join(GenreSeparator, info.Screenshots));
        // Asked with none given is kept as an empty text, so the store is not asked again.
        P("$categories", info.Categories is null ? null : string.Join(GenreSeparator, info.Categories));
        cmd.ExecuteNonQuery();
    }

    // ---- collections ----

    public IReadOnlyList<GameCollection> Collections()
    {
        using var c = Open();
        var members = new Dictionary<long, List<string>>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT collection_id, game_id FROM collection_games ORDER BY added, rowid";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long id = r.GetInt64(0);
                if (!members.TryGetValue(id, out var list)) members[id] = list = [];
                list.Add(r.GetString(1));
            }
        }
        var result = new List<GameCollection>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id, name, created FROM collections ORDER BY created, id";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long id = r.GetInt64(0);
                result.Add(new GameCollection(id, r.GetString(1), members.TryGetValue(id, out var m) ? m : [], ParseDate(r.GetString(2))));
            }
        }
        return result;
    }

    public GameCollection CreateCollection(string name, DateTime nowUtc)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) throw new ArgumentException("a collection needs a name", nameof(name));
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO collections (name, created) VALUES ($n, $t) RETURNING id";
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$t", FormatDate(nowUtc));
        long id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        _log.Line($"library: collection {id} '{name}' made");
        return new GameCollection(id, name, [], nowUtc);
    }

    public void AddToCollection(long collectionId, string gameId, DateTime nowUtc)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO collection_games (collection_id, game_id, added)
            SELECT $c, $g, $t WHERE EXISTS (SELECT 1 FROM collections WHERE id = $c)
            """;
        cmd.Parameters.AddWithValue("$c", collectionId);
        cmd.Parameters.AddWithValue("$g", gameId);
        cmd.Parameters.AddWithValue("$t", FormatDate(nowUtc));
        cmd.ExecuteNonQuery();
    }

    public void RemoveFromCollection(long collectionId, string gameId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM collection_games WHERE collection_id = $c AND game_id = $g COLLATE NOCASE";
        cmd.Parameters.AddWithValue("$c", collectionId);
        cmd.Parameters.AddWithValue("$g", gameId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteCollection(long collectionId)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var sql in new[] { "DELETE FROM collection_games WHERE collection_id = $c", "DELETE FROM collections WHERE id = $c" })
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$c", collectionId);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        _log.Line($"library: collection {collectionId} removed");
    }

    private const char GenreSeparator = '\n';

    private static IReadOnlyList<string> SplitGenres(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Split(GenreSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // Sortable UTC text, so "ORDER BY last_played" and "<" compare correctly.
    private static string FormatDate(DateTime d) =>
        (d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : DateTime.SpecifyKind(d, DateTimeKind.Utc)).ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);

    private static DateTime ParseDate(string s) =>
        DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
}

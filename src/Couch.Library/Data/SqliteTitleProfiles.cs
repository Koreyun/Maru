using System.Globalization;
using System.Text.Json;
using Couch.Core.Logging;
using Couch.Core.Profiles;
using Microsoft.Data.Sqlite;
using Serilog;

namespace Couch.Library.Data;

/// <summary>
/// A game's or a film's own picture and sound in library.db's
/// title_profiles side table, one row per title key ("game:steam:440", "film:12", "show:3"), the
/// profile as JSON. Like every side table it is made with CREATE TABLE IF NOT EXISTS and never
/// counted in user_version, so an older Maru opens the same file as before and simply does not
/// read it. Films and shows are kept here too, beside the games: one place for every title's
/// profile, and media.db (rebuilt by a rescan) never has to keep them.
/// </summary>
public sealed class SqliteTitleProfiles : ITitleProfiles
{
    /// <summary>Safe to run again; changes no table an older Maru reads.</summary>
    public const string SideTable = """
        CREATE TABLE IF NOT EXISTS title_profiles (
            title_key  TEXT PRIMARY KEY COLLATE NOCASE,
            profile    TEXT NOT NULL,
            updated    TEXT NOT NULL
        );
        """;

    private readonly string _connectionString;
    private readonly string _databasePath;
    private readonly ILogger _log;
    private readonly Func<DateTime> _utcNow;

    /// <param name="databasePath">library.db (<see cref="SqliteGameLibrary.DatabasePath"/>); opened
    /// per call, never held.</param>
    public SqliteTitleProfiles(string databasePath, ILogger log, Func<DateTime>? utcNow = null)
    {
        _log = log;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _databasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = SideTable;
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    // The table, kept in memory while library.db is unchanged on disk. Every focus move on a game
    // or film asks for its profile (the X menu's Picture and sound line, read for the button hints),
    // and opening library.db for each ask cost the interface thread 2 to 40 ms a move. Set drops it;
    // a write by anything else
    // (another program, a restored file) changes the file's size or time, and the next ask reads again.
    private readonly object _gate = new();
    private Dictionary<string, string>? _rows;
    private (long, long, long, long) _rowsStamp;
    private int _reads;

    /// <summary>How many times the table was read from disk (tests: once while nothing changes).</summary>
    public int TableReads => Volatile.Read(ref _reads);

    public TitleProfile? Get(string key)
    {
        string? json;
        lock (_gate)
        {
            var stamp = Stamp();
            if (_rows is null || stamp != _rowsStamp)
            {
                _rows = ReadAll();
                _rowsStamp = stamp;
                Interlocked.Increment(ref _reads);
            }
            _rows.TryGetValue(key, out json);
        }
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<TitleProfile>(json) is { IsEmpty: false } p ? p : null; }
        catch (JsonException ex)
        {
            _log.Warn($"title profile: the saved profile for {key} cannot be read ({ex.Message}); it plays as the TV is");
            return null;
        }
    }

    private Dictionary<string, string> ReadAll()
    {
        var rows = new Dictionary<string, string>(AsciiNoCase.Instance);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT title_key, profile FROM title_profiles";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            if (!r.IsDBNull(0) && !r.IsDBNull(1)) rows[r.GetString(0)] = r.GetString(1);
        return rows;
    }

    /// <summary>library.db's and its write-ahead log's size and last write (a write by any connection
    /// moves one of them).</summary>
    private (long, long, long, long) Stamp()
    {
        static (long, long) Of(string path)
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : (-1, 0);
        }
        var (dbLength, dbTime) = Of(_databasePath);
        var (walLength, walTime) = Of(_databasePath + "-wal");
        return (dbLength, dbTime, walLength, walTime);
    }

    /// <summary>SQLite's NOCASE: only A to Z fold, as the column's collation does.</summary>
    private sealed class AsciiNoCase : IEqualityComparer<string>
    {
        public static readonly AsciiNoCase Instance = new();

        private static char Fold(char c) => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;

        public bool Equals(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null || x.Length != y.Length) return false;
            for (int i = 0; i < x.Length; i++)
                if (Fold(x[i]) != Fold(y[i])) return false;
            return true;
        }

        public int GetHashCode(string s)
        {
            var h = new HashCode();
            foreach (char c in s) h.Add(Fold(c));
            return h.ToHashCode();
        }
    }

    public void Set(string key, TitleProfile? profile)
    {
        lock (_gate) _rows = null;
        try { Write(key, profile); }
        finally { lock (_gate) _rows = null; }
    }

    private void Write(string key, TitleProfile? profile)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        if (profile is null || profile.IsEmpty)
        {
            cmd.CommandText = "DELETE FROM title_profiles WHERE title_key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.ExecuteNonQuery();
            _log.Line($"title profile: {key}: back to as the TV is");
            return;
        }
        cmd.CommandText = """
            INSERT INTO title_profiles (title_key, profile, updated) VALUES ($k, $p, $t)
            ON CONFLICT (title_key) DO UPDATE SET profile = excluded.profile, updated = excluded.updated
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$p", JsonSerializer.Serialize(profile));
        cmd.Parameters.AddWithValue("$t", _utcNow().ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        _log.Line($"title profile: {key}: {profile.Describe()}");
    }
}

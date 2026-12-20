using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Couch.Library.Import;

/// <summary>What GOG Galaxy's database says about one GOG game.</summary>
public sealed record GalaxyGame(
    string ProductId,
    string? Title,
    TimeSpan PlayTime,
    DateTime? LastPlayedUtc,
    IReadOnlyList<string> Genres,
    bool Installed,
    string? InstallPath);

/// <summary>What was read, and notes on what the database did not have.</summary>
public sealed record GalaxyData(IReadOnlyDictionary<string, GalaxyGame> Games, IReadOnlyList<string> Notes)
{
    public static readonly GalaxyData Empty = new(new Dictionary<string, GalaxyGame>(), []);
}

/// <summary>
/// GOG Galaxy 2.0's own database, C:\ProgramData\GOG.com\Galaxy\storage\galaxy-2.0.db, read
/// only. Galaxy keeps it open (often with a write-ahead log), so it is never opened in place:
/// the file and its -wal are copied with shared access to a temporary folder, read there, and
/// the copy deleted. Galaxy's own file is never locked or changed.
/// </summary>
/// <remarks>
/// The tables used, keyed by Galaxy's release key ("gog_&lt;product id&gt;" for GOG games):
/// GameTimes (releaseKey, minutesInGame), LastPlayedDates (gameReleaseKey, lastPlayedDate),
/// GamePieces + GamePieceTypes (type "originalTitle"/"title" = {"title": ...}, "originalMeta"/
/// "meta" = {"genres": [...]}), InstalledBaseProducts (productId, installationPath when
/// present). Galaxy is not installed on the test PC, so this layout comes from Galaxy's
/// published schema as other tools read it and is checked against a database built in the
/// tests, not a real one. Every table and column is looked up first; a missing one is a note,
/// never an error.
/// </remarks>
public static class GogGalaxyDatabase
{
    public const string DefaultPath = @"C:\ProgramData\GOG.com\Galaxy\storage\galaxy-2.0.db";

    public const string ReleaseKeyPrefix = "gog_";

    /// <summary>Copies the database aside and reads it. Null when there is no database at <paramref name="path"/>.</summary>
    public static GalaxyData? ReadCopy(string path)
    {
        if (!File.Exists(path)) return null;
        string dir = Path.Combine(Path.GetTempPath(), "couch-galaxy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string copy = Path.Combine(dir, "galaxy-2.0.db");
            CopyShared(path, copy);
            if (File.Exists(path + "-wal")) CopyShared(path + "-wal", copy + "-wal");
            return Read(copy);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void CopyShared(string from, string to)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        source.CopyTo(target);
    }

    /// <summary>Reads a database file (a copy: SQLite may still replay a write-ahead log into it).</summary>
    public static GalaxyData Read(string databasePath)
    {
        var notes = new List<string>();
        var cs = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false };
        using var c = new SqliteConnection(cs.ToString());
        c.Open();
        var columns = Columns(c);

        var times = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (Has(columns, notes, "GameTimes", "releaseKey", "minutesInGame"))
        {
            // One row per Galaxy user; the most any user played is the figure.
            foreach (var (key, minutes) in Rows(c, "SELECT releaseKey, MAX(minutesInGame) FROM GameTimes GROUP BY releaseKey", r => (r.GetString(0), r.IsDBNull(1) ? 0 : r.GetInt64(1))))
                times[key] = Math.Max(0, minutes);
        }

        var lastPlayed = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (Has(columns, notes, "LastPlayedDates", "gameReleaseKey", "lastPlayedDate"))
        {
            foreach (var (key, text) in Rows(c, "SELECT gameReleaseKey, MAX(lastPlayedDate) FROM LastPlayedDates GROUP BY gameReleaseKey", r => (r.GetString(0), r.IsDBNull(1) ? null : r.GetValue(1)?.ToString())))
                if (ParseDate(text) is { } d) lastPlayed[key] = d;
        }

        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var genres = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (Has(columns, notes, "GamePieces", "releaseKey", "gamePieceTypeId", "value") && Has(columns, notes, "GamePieceTypes", "id", "type"))
        {
            // The user's own edits ("title", "meta") win over Galaxy's originals.
            var pieces = Rows(c, """
                SELECT p.releaseKey, t.type, p.value FROM GamePieces p JOIN GamePieceTypes t ON t.id = p.gamePieceTypeId
                WHERE t.type IN ('originalTitle', 'title', 'originalMeta', 'meta')
                ORDER BY CASE t.type WHEN 'originalTitle' THEN 0 WHEN 'originalMeta' THEN 0 ELSE 1 END
                """, r => (Key: r.GetString(0), Type: r.GetString(1), Value: r.IsDBNull(2) ? null : r.GetString(2)));
            foreach (var p in pieces)
            {
                if (p.Value is null) continue;
                if (p.Type.EndsWith("itle", StringComparison.Ordinal) && JsonString(p.Value, "title") is { } t) titles[p.Key] = t;
                else if (p.Type.EndsWith("eta", StringComparison.Ordinal) && JsonGenres(p.Value) is { Count: > 0 } g) genres[p.Key] = g;
            }
        }

        var installed = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (Has(columns, notes, "InstalledBaseProducts", "productId"))
        {
            bool hasPath = columns.TryGetValue("InstalledBaseProducts", out var ib) && ib.Contains("installationPath");
            string sql = hasPath ? "SELECT productId, installationPath FROM InstalledBaseProducts" : "SELECT productId, NULL FROM InstalledBaseProducts";
            foreach (var (id, path) in Rows(c, sql, r => (Convert.ToString(r.GetValue(0), CultureInfo.InvariantCulture)!, r.IsDBNull(1) ? null : r.GetString(1))))
                installed[ReleaseKeyPrefix + id] = path;
        }

        var keys = times.Keys.Concat(lastPlayed.Keys).Concat(titles.Keys).Concat(genres.Keys).Concat(installed.Keys)
            .Where(k => k.StartsWith(ReleaseKeyPrefix, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var games = new Dictionary<string, GalaxyGame>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            string id = key[ReleaseKeyPrefix.Length..];
            games[id] = new GalaxyGame(id,
                titles.GetValueOrDefault(key),
                TimeSpan.FromMinutes(times.GetValueOrDefault(key)),
                lastPlayed.TryGetValue(key, out var lp) ? lp : null,
                genres.GetValueOrDefault(key) ?? [],
                installed.ContainsKey(key),
                installed.GetValueOrDefault(key));
        }
        return new GalaxyData(games, notes);
    }

    private static Dictionary<string, HashSet<string>> Columns(SqliteConnection c)
    {
        var tables = Rows(c, "SELECT name FROM sqlite_master WHERE type = 'table'", r => r.GetString(0));
        var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tables)
        {
            // Table names come from the database itself; quote them for PRAGMA.
            result[t] = new HashSet<string>(Rows(c, $"PRAGMA table_info(\"{t.Replace("\"", "\"\"")}\")", r => r.GetString(1)), StringComparer.OrdinalIgnoreCase);
        }
        return result;
    }

    private static bool Has(Dictionary<string, HashSet<string>> columns, List<string> notes, string table, params string[] wanted)
    {
        if (!columns.TryGetValue(table, out var cols)) { notes.Add($"gog galaxy: no {table} table"); return false; }
        var missing = wanted.Where(w => !cols.Contains(w)).ToList();
        if (missing.Count == 0) return true;
        notes.Add($"gog galaxy: {table} has no {string.Join(", ", missing)}");
        return false;
    }

    private static List<T> Rows<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> read)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(read(r));
        return list;
    }

    /// <summary>Galaxy writes "2021-02-14 13:15:49" (UTC); ISO forms and Unix seconds are accepted too.</summary>
    public static DateTime? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long unix) && unix > 0)
            return DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
    }

    private static string? JsonString(string json, string property)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(property, out var v)
                && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>{"genres": ["Role-playing", ...]}; genres given as {"name": ...} objects are read too.</summary>
    private static List<string>? JsonGenres(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("genres", out var g) || g.ValueKind != JsonValueKind.Array) return null;
            var list = new List<string>();
            foreach (var e in g.EnumerateArray())
            {
                string? name = e.ValueKind switch
                {
                    JsonValueKind.String => e.GetString(),
                    JsonValueKind.Object when e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String => n.GetString(),
                    _ => null,
                };
                if (!string.IsNullOrWhiteSpace(name) && !list.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase)) list.Add(name.Trim());
            }
            return list;
        }
        catch (JsonException) { return null; }
    }
}

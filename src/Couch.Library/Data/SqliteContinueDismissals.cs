using System.Globalization;
using Couch.Core.Browse;
using Couch.Core.Logging;
using Microsoft.Data.Sqlite;
using Serilog;

namespace Couch.Library.Data;

/// <summary>
/// "Remove from Continue" (Home's Continue row), kept in library.db's continue_dismissed side
/// table: one row per item put aside, with when. Like every side table it is made with CREATE
/// TABLE IF NOT EXISTS and never counted in user_version, so an older Maru opens the same file as
/// before and simply does not read it. Films and episodes are kept here too (by "film:12" and
/// "show:3"), so the one row has one place for what it hides, whether or not media.db opens.
/// </summary>
public sealed class SqliteContinueDismissals : IContinueDismissals
{
    /// <summary>Safe to run again; changes no table an older Maru reads.</summary>
    public const string SideTable = """
        CREATE TABLE IF NOT EXISTS continue_dismissed (
            item_key   TEXT PRIMARY KEY COLLATE NOCASE,
            dismissed  TEXT NOT NULL
        );
        """;

    private readonly string _connectionString;
    private readonly ILogger _log;

    /// <param name="databasePath">library.db (<see cref="SqliteGameLibrary.DatabasePath"/>); opened per call, never held.</param>
    public SqliteContinueDismissals(string databasePath, ILogger log)
    {
        _log = log;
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

    public IReadOnlyDictionary<string, DateTime> All()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT item_key, dismissed FROM continue_dismissed";
        using var r = cmd.ExecuteReader();
        var all = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        while (r.Read())
        {
            if (DateTime.TryParse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
                all[r.GetString(0)] = at.ToUniversalTime();
        }
        return all;
    }

    public void Dismiss(string key, DateTime nowUtc)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO continue_dismissed (item_key, dismissed) VALUES ($k, $t)
            ON CONFLICT (item_key) DO UPDATE SET dismissed = excluded.dismissed
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$t", nowUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        _log.Line($"library: {key} removed from Continue until it is played again");
    }

    public void Forget(IEnumerable<string> keys)
    {
        var list = keys.ToList();
        if (list.Count == 0) return;
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var key in list)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM continue_dismissed WHERE item_key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        _log.Debug("{Line:l}", $"library: {list.Count} Continue removal(s) spent (played again since)");
    }
}

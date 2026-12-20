using System.Globalization;
using Couch.Core.Logging;
using Couch.Library.Games;
using Microsoft.Data.Sqlite;
using Serilog;

namespace Couch.Library.Data;

/// <summary>
/// The person's completion status and rating for each game (X on a game). Its own interface, not
/// on <see cref="IGameLibrary"/>, so a library without them (a test fake, the in-memory stand-in)
/// simply keeps them in memory.
/// </summary>
public interface IGameMarks
{
    /// <summary>Every game with a mark, by game id (case-insensitive).</summary>
    IReadOnlyDictionary<string, GameMark> Marks();

    /// <summary>Sets (or with null clears) how far the person got.</summary>
    void SetCompletion(string gameId, CompletionStatus? status);

    /// <summary>Sets (or with null or 0 clears) the person's stars, 1 to <see cref="GameMarks.MaxRating"/>.</summary>
    void SetRating(string gameId, int? stars);
}

/// <summary>Marks kept in memory: tests, screenshots, and the stand-in when library.db cannot be opened.</summary>
public sealed class InMemoryGameMarks(IReadOnlyDictionary<string, GameMark>? start = null) : IGameMarks
{
    private readonly Dictionary<string, GameMark> _marks = start is null
        ? new(StringComparer.OrdinalIgnoreCase)
        : new(start, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, GameMark> Marks() => new Dictionary<string, GameMark>(_marks, StringComparer.OrdinalIgnoreCase);

    public void SetCompletion(string gameId, CompletionStatus? status) => Put(gameId, GameMarks.Of(_marks, gameId) with { Completion = status });

    public void SetRating(string gameId, int? stars) => Put(gameId, GameMarks.Of(_marks, gameId) with { Rating = GameMarks.ClampRating(stars) });

    private void Put(string id, GameMark mark) => _marks[id] = mark;
}

/// <summary>
/// The marks in library.db's game_marks side table, beside <see cref="SqliteGameLibrary"/>'s own
/// tables. Like every side table it is made with CREATE TABLE IF NOT EXISTS and never counted in
/// user_version, so an older Maru opens the same file as before and simply does not read it.
/// <para>
/// A row, once there, is the person's: clearing a status keeps the row (with nulls). Rows an
/// older Maru seeded from an import carry source 'playnite' and are read like any other.
/// </para>
/// </summary>
public sealed class SqliteGameMarks : IGameMarks
{
    /// <summary>Safe to run again; changes no table an older Maru reads.</summary>
    public const string SideTable = """
        CREATE TABLE IF NOT EXISTS game_marks (
            game_id     TEXT PRIMARY KEY COLLATE NOCASE,
            completion  TEXT,
            rating      INTEGER,
            source      TEXT NOT NULL,
            updated     TEXT NOT NULL
        );
        """;

    private readonly string _connectionString;
    private readonly ILogger _log;
    private readonly Func<DateTime> _utcNow;

    /// <param name="databasePath">library.db (<see cref="SqliteGameLibrary.DatabasePath"/>); opened per call, never held.</param>
    public SqliteGameMarks(string databasePath, ILogger log, Func<DateTime>? utcNow = null)
    {
        _log = log;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        using var c = Open();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = SideTable;
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    public IReadOnlyDictionary<string, GameMark> Marks()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT game_id, completion, rating FROM game_marks";
        using var r = cmd.ExecuteReader();
        var result = new Dictionary<string, GameMark>(StringComparer.OrdinalIgnoreCase);
        while (r.Read())
        {
            var mark = new GameMark(
                r.IsDBNull(1) ? null : ParseStatus(r.GetString(1)),
                r.IsDBNull(2) ? null : GameMarks.ClampRating(r.GetInt32(2)));
            if (!mark.IsEmpty) result[r.GetString(0)] = mark;
        }
        return result;
    }

    public void SetCompletion(string gameId, CompletionStatus? status) =>
        Upsert(gameId, "completion", status?.ToString(), $"completion={status?.ToString() ?? "none"}");

    public void SetRating(string gameId, int? stars)
    {
        int? clamped = GameMarks.ClampRating(stars);
        Upsert(gameId, "rating", clamped, $"rating={clamped?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
    }

    private void Upsert(string gameId, string column, object? value, string what)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        // column is one of two fixed names, never input.
        cmd.CommandText = $"""
            INSERT INTO game_marks (game_id, {column}, source, updated) VALUES ($id, $v, 'maru', $t)
            ON CONFLICT (game_id) DO UPDATE SET {column} = excluded.{column}, source = 'maru', updated = excluded.updated
            """;
        cmd.Parameters.AddWithValue("$id", gameId);
        cmd.Parameters.AddWithValue("$v", value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", _utcNow().ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        _log.Line($"library: {gameId} {what}");
    }

    private static CompletionStatus? ParseStatus(string text) =>
        Enum.TryParse<CompletionStatus>(text, out var s) && Enum.IsDefined(s) ? s : null;
}

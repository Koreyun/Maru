using System.Globalization;

namespace Couch.Media.Data;

/// <summary>One stretch of watching kept in media.db's watch_history (the play stats).</summary>
public sealed record WatchRecord(string Kind, string ItemKey, string Title, DateTime StartedUtc, DateTime EndedUtc, double Seconds, bool Finished, string? Art);

/// <summary>
/// How much of a film or episode one save of the player covers, from the play state before
/// and after it (the player saves when it stops, and at checkpoints while it plays). Watched
/// to the end (the play count went up): from where it started to the end. Otherwise from the
/// resume point before to the one after. A seek back counts nothing, a seek forward counts the
/// part skipped (the player says where, not what was seen). Saves that are not the player's
/// (marked watched by hand, a Kodi import) never come here.
/// </summary>
public static class WatchSegments
{
    /// <summary>Seconds watched by this save, and whether it reached the end.</summary>
    public static (double Seconds, bool Finished) Between(PlayState before, PlayState after)
    {
        if (after.LastPlayedUtc is null || after.LastPlayedUtc == before.LastPlayedUtc && after.PlayCount == before.PlayCount && after.ResumeSeconds == before.ResumeSeconds)
            return (0, false);
        // A file already watched (no resume point) starts again from the beginning.
        double from = before.ResumeSeconds ?? 0;
        if (after.PlayCount > before.PlayCount)
        {
            double end = after.DurationSeconds ?? before.DurationSeconds ?? from;
            return (Math.Max(0, end - from), true);
        }
        // Stopped too near the start to keep a resume point: nothing worth counting.
        if (after.ResumeSeconds is not { } to) return (0, false);
        return (Math.Max(0, to - from), false);
    }
}

// The watch_history side table. Made with IF NOT EXISTS the
// first time it is used and never counted in user_version, like file_settings, so the installed
// build still opens media.db and never reads it. Each row keeps the film's or episode's name and
// art as they were, so the stats outlive a file removed from the library. Saves of the same file
// less than MergeGap apart (the player's checkpoints along one evening) add to one row.
public sealed partial class MediaDatabase
{
    private const string WatchHistoryTable = """
        CREATE TABLE IF NOT EXISTS watch_history (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            file_id INTEGER NOT NULL,
            kind TEXT NOT NULL,
            item_key TEXT NOT NULL,
            title TEXT NOT NULL,
            art TEXT,
            started_utc TEXT NOT NULL,
            ended_utc TEXT NOT NULL,
            seconds REAL NOT NULL,
            finished INTEGER NOT NULL DEFAULT 0
        )
        """;

    /// <summary>Saves of one file closer than this add to the same row.</summary>
    public static readonly TimeSpan WatchMergeGap = TimeSpan.FromMinutes(10);

    private bool _watchHistoryReady;

    private void EnsureWatchHistory()
    {
        if (_watchHistoryReady) return;
        EnsureSideTable("watch_history", WatchHistoryTable);
        if (!_readOnly) Exec("CREATE INDEX IF NOT EXISTS watch_history_file ON watch_history (file_id, ended_utc)");
        _watchHistoryReady = true;
    }

    /// <summary>
    /// Records what the player's save covered (<see cref="WatchSegments.Between"/>), ending now.
    /// Returns the seconds counted (0: nothing recorded). A file that is not a film or an episode
    /// (an extra) is not recorded.
    /// </summary>
    public double RecordWatch(long fileId, PlayState before, PlayState after)
    {
        var (seconds, finished) = WatchSegments.Between(before, after);
        if (seconds <= 0 && !finished) return 0;
        var item = WatchedItem(fileId);
        if (item is null) return 0;
        EnsureWatchHistory();
        var now = _utcNow();
        var started = now - TimeSpan.FromSeconds(seconds);
        var last = Query("SELECT id, ended_utc, finished FROM watch_history WHERE file_id = $f ORDER BY ended_utc DESC LIMIT 1",
            r => (Id: r.GetInt64(0), Ended: Time(r, 1), Finished: r.GetInt64(2) != 0), ("$f", fileId)).FirstOrDefault();
        bool merges = last.Ended is { } ended && started - ended <= WatchMergeGap;
        // Past WatchedAfter (90 %) a save counts the rest of the film to its end and marks it finished;
        // the player's next checkpoints, still short of ResumeBefore (95 %), moved on from a resume
        // point inside that counted stretch and added it again: about 5 % too much per film. Going on
        // from a resume point after this evening's row already counted
        // the end adds nothing more; the row's end time still moves. Only inside that counted
        // stretch: a scene watched again after a seek back, or the film
        // started over within the merge gap, is watching that was not counted, and counts.
        if (merges && last.Finished && !finished && before.ResumeSeconds is { } from && after.ResumeSeconds > from
            && CountedToEndFrom(fileId, after.DurationSeconds ?? before.DurationSeconds) is { } counted && from >= counted)
        {
            Exec("UPDATE watch_history SET ended_utc = $e WHERE id = $id", ("$e", Stamp(now)), ("$id", last.Id));
            return 0;
        }
        if (merges)
            Exec("UPDATE watch_history SET ended_utc = $e, seconds = seconds + $s, finished = MAX(finished, $d), title = $t, art = COALESCE($a, art) WHERE id = $id",
                ("$e", Stamp(now)), ("$s", seconds), ("$d", finished ? 1 : 0), ("$t", item.Value.Title), ("$a", item.Value.Art), ("$id", last.Id));
        else
            Exec("""
                 INSERT INTO watch_history (file_id, kind, item_key, title, art, started_utc, ended_utc, seconds, finished)
                 VALUES ($f, $k, $i, $t, $a, $b, $e, $s, $d)
                 """,
                ("$f", fileId), ("$k", item.Value.Kind), ("$i", item.Value.Key), ("$t", item.Value.Title), ("$a", item.Value.Art),
                ("$b", Stamp(started)), ("$e", Stamp(now)), ("$s", seconds), ("$d", finished ? 1 : 0));
        if (finished)
            lock (_countedToEnd) _countedToEnd[fileId] = before.ResumeSeconds ?? 0;
        return seconds;
    }

    /// <summary>Per file, where the last save that counted to the end began (WatchSegments.Between's
    /// from).</summary>
    private readonly Dictionary<long, double> _countedToEnd = [];

    /// <summary>
    /// Where the stretch counted to the end by this file's last finishing save began: remembered
    /// from that save, or, after a restart, WatchedAfter of the length (the earliest a plain play
    /// counts to the end). Null when the length is not known: then that save counted nothing past
    /// its start, and nothing after it is counted twice.
    /// </summary>
    private double? CountedToEndFrom(long fileId, double? duration)
    {
        if (duration is not > 0) return null;
        lock (_countedToEnd)
            if (_countedToEnd.TryGetValue(fileId, out double from)) return from;
        return duration * Couch.Media.Playback.PlaybackRules.Default.WatchedAfter;
    }

    /// <summary>Every stretch of watching, oldest first.</summary>
    public IReadOnlyList<WatchRecord> WatchHistory()
    {
        EnsureWatchHistory();
        return Query("SELECT kind, item_key, title, started_utc, ended_utc, seconds, finished, art FROM watch_history ORDER BY started_utc",
            r => new WatchRecord(r.GetString(0), r.GetString(1), r.GetString(2), Time(r, 3)!.Value, Time(r, 4)!.Value, r.GetDouble(5), r.GetInt64(6) != 0, Str(r, 7)));
    }

    /// <summary>The film or episode behind a file: its kind, a key that survives a rescan (the name,
    /// not the row id), its name and art.</summary>
    private (string Kind, string Key, string Title, string? Art)? WatchedItem(long fileId)
    {
        var film = Query("""
                         SELECT f.title, f.year, f.fanart, f.poster FROM files x JOIN films f ON f.id = x.film_id WHERE x.id = $f
                         """,
            r => (Title: r.GetString(0), Year: Int(r, 1), Art: Str(r, 2) ?? Str(r, 3)), ("$f", fileId)).FirstOrDefault();
        if (film.Title is not null)
            return ("film", $"film:{film.Title.ToLowerInvariant()}|{film.Year?.ToString(CultureInfo.InvariantCulture) ?? ""}", film.Title, film.Art);
        var episode = Query("""
                            SELECT s.title, n.number, e.number, e.title, s.fanart, e.thumb FROM episodes e
                            JOIN seasons n ON n.id = e.season_id JOIN shows s ON s.id = n.show_id WHERE e.file_id = $f
                            """,
            r => (Show: r.GetString(0), Season: r.GetInt32(1), Number: r.GetInt32(2), Name: Str(r, 3), Art: Str(r, 4) ?? Str(r, 5)), ("$f", fileId)).FirstOrDefault();
        if (episode.Show is null) return null;
        string title = $"{episode.Show}: S{episode.Season}E{episode.Number}" + (episode.Name is { Length: > 0 } n ? $" {n}" : "");
        return ("episode", $"episode:{episode.Show.ToLowerInvariant()}|{episode.Season}|{episode.Number}", title, episode.Art);
    }
}

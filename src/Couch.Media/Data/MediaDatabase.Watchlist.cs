namespace Couch.Media.Data;

/// <summary>A film or show put on the watchlist, and when.</summary>
public sealed record WatchlistEntry(string Kind, long Id, DateTime AddedUtc);

// The watchlist side table: films and shows you mean to
// watch. Made with IF NOT EXISTS the first time it is used and never counted in user_version,
// like file_settings and watch_history, so the installed build still opens media.db. Rows are by
// the film's or show's id; one that has left the library is skipped where the list is shown.
public sealed partial class MediaDatabase
{
    public const string WatchlistFilm = "film", WatchlistShow = "show";

    private bool _watchlistReady;

    private void EnsureWatchlist()
    {
        if (_watchlistReady) return;
        EnsureSideTable("watchlist", """
             CREATE TABLE IF NOT EXISTS watchlist (
                 kind TEXT NOT NULL,
                 item_id INTEGER NOT NULL,
                 added_utc TEXT NOT NULL,
                 PRIMARY KEY (kind, item_id)
             )
             """);
        _watchlistReady = true;
    }

    /// <summary>Puts a film or show on the watchlist (keeping when it was first added), or takes it off.</summary>
    public void SetOnWatchlist(string kind, long id, bool on)
    {
        if (kind is not (WatchlistFilm or WatchlistShow)) throw new ArgumentException("film or show", nameof(kind));
        EnsureWatchlist();
        if (on) Exec("INSERT OR IGNORE INTO watchlist (kind, item_id, added_utc) VALUES ($k, $i, $t)", ("$k", kind), ("$i", id), ("$t", Stamp(_utcNow())));
        else Exec("DELETE FROM watchlist WHERE kind = $k AND item_id = $i", ("$k", kind), ("$i", id));
    }

    /// <summary>Everything on the watchlist, the newest first.</summary>
    public IReadOnlyList<WatchlistEntry> Watchlist()
    {
        EnsureWatchlist();
        return Query("SELECT kind, item_id, added_utc FROM watchlist ORDER BY added_utc DESC",
            r => new WatchlistEntry(r.GetString(0), r.GetInt64(1), Time(r, 2) ?? DateTime.MinValue));
    }
}

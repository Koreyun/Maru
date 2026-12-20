namespace Couch.Core.Browse;

/// <summary>What a Continue tile carries on with.</summary>
public enum ContinueKind
{
    /// <summary>A game played before: A plays it.</summary>
    Game,

    /// <summary>A film stopped part-way: A resumes it.</summary>
    Film,

    /// <summary>The next episode of a show you started: A plays it (or resumes it).</summary>
    Episode,
}

/// <summary>
/// One thing Home's Continue row could hold. <paramref name="Key"/> names what "Remove from
/// Continue" puts aside: "game:steam:440", "film:12", and for an episode its show, "show:3" (the
/// next episode after this one would otherwise take its place at once).
/// <paramref name="ActivityUtc"/> is when it was last played.
/// </summary>
public sealed record ContinueCandidate(string Key, ContinueKind Kind, DateTime ActivityUtc)
{
    public static string GameKey(string gameId) => "game:" + gameId;
    public static string FilmKey(long filmId) => "film:" + filmId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public static string ShowKey(long showId) => "show:" + showId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Home's one Continue row: the last games played, films
/// stopped part-way and the next episode of shows you started, in one row, most recent activity
/// first, at most <see cref="Limit"/>. The callers leave out what is finished (a film watched to
/// the end, a show with nothing left) or hidden (a hidden game); this rule merges, orders and
/// leaves out what the person removed.
/// <para>
/// "Remove from Continue" is kept until the next activity: a removal stamped at T hides the item
/// while its last activity is at or before T, so playing it again brings it back, and nothing
/// else ever does. Pure: tested without a window or a database.
/// </para>
/// </summary>
public static class ContinueRule
{
    /// <summary>The most tiles the row holds (Home's row limit).</summary>
    public const int Limit = 10;

    /// <summary>The candidates the row shows, most recent activity first (ties: games, then films, then episodes; then the key).</summary>
    public static IReadOnlyList<T> Order<T>(IEnumerable<T> items, Func<T, ContinueCandidate> about,
        IReadOnlyDictionary<string, DateTime>? dismissed = null, int limit = Limit) =>
        [.. items.Select(i => (Item: i, About: about(i)))
            .Where(x => !IsDismissed(x.About, dismissed))
            // One tile per key: a film's versions or a show's episodes never show twice.
            .GroupBy(x => x.About.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.MaxBy(x => x.About.ActivityUtc))
            .OrderByDescending(x => x.About.ActivityUtc)
            .ThenBy(x => x.About.Kind)
            .ThenBy(x => x.About.Key, StringComparer.Ordinal)
            .Take(Math.Max(0, limit))
            .Select(x => x.Item)];

    /// <summary>Removed from Continue, and not played since.</summary>
    public static bool IsDismissed(ContinueCandidate c, IReadOnlyDictionary<string, DateTime>? dismissed) =>
        dismissed is not null && dismissed.TryGetValue(c.Key, out var at) && c.ActivityUtc <= at;

    /// <summary>
    /// The removals still worth keeping: one whose item has been played since is spent and can be
    /// forgotten (the row would show the item anyway). <paramref name="activity"/> gives an item's
    /// last activity by key, or null when the item is gone from the libraries.
    /// </summary>
    public static IReadOnlyList<string> Spent(IReadOnlyDictionary<string, DateTime> dismissed, Func<string, DateTime?> activity) =>
        [.. dismissed.Where(d => activity(d.Key) is { } when && when > d.Value).Select(d => d.Key).Order(StringComparer.Ordinal)];
}

/// <summary>
/// Where "Remove from Continue" is kept: library.db's continue_dismissed side table in the shell
/// (Couch.Library SqliteContinueDismissals), memory in tests and screenshots.
/// </summary>
public interface IContinueDismissals
{
    /// <summary>Every removal: the item's key and when it was removed (UTC).</summary>
    IReadOnlyDictionary<string, DateTime> All();

    /// <summary>Puts an item aside until it is played again.</summary>
    void Dismiss(string key, DateTime nowUtc);

    /// <summary>Forgets removals (spent ones, <see cref="ContinueRule.Spent"/>).</summary>
    void Forget(IEnumerable<string> keys);
}

/// <summary>Removals kept in memory: tests, screenshots, and the stand-in when library.db cannot be opened.</summary>
public sealed class InMemoryContinueDismissals : IContinueDismissals
{
    private readonly Dictionary<string, DateTime> _all = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, DateTime> All() => new Dictionary<string, DateTime>(_all, StringComparer.OrdinalIgnoreCase);

    public void Dismiss(string key, DateTime nowUtc) => _all[key] = nowUtc;

    public void Forget(IEnumerable<string> keys)
    {
        foreach (var k in keys) _all.Remove(k);
    }
}

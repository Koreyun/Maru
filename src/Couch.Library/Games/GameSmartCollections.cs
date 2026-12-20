namespace Couch.Library.Games;

/// <summary>
/// The collections Maru makes by itself from what it knows about each game. Stored by name in
/// views.json (a grid's filter), so never rename.
/// </summary>
public enum SmartCollection
{
    /// <summary>Plays on one screen with others: the Steam store's local co-op or shared/split screen
    /// categories.</summary>
    CouchCoop,

    /// <summary>Beaten in under <see cref="GameSmartCollections.ShortUnder"/> of your own play, or
    /// that short to beat by IGDB's figure when there is one.</summary>
    ShortGames,

    /// <summary>Played in the last <see cref="GameSmartCollections.RecentWindow"/>, most recent
    /// first.</summary>
    RecentlyPlayed,

    /// <summary>Never played (no play time, never launched) or marked Not played; newest in the
    /// library first.</summary>
    NotPlayedYet,
}

/// <summary>
/// The smart collections' rules: which games each holds, in what order, and when its row shows
/// (at least <see cref="MinimumGames"/>). Pure: from a library snapshot, the person's marks and
/// the time, so each rule is tested without a window.
/// <para>
/// Short games: HowLongToBeat cannot be asked offline (it has no API, and Maru asks nothing a
/// person did not choose), so "short" is what this PC knows: a game whose completion is Beaten
/// or Completed with under <see cref="ShortUnder"/> of play (the larger of the store's figure and
/// Maru's own). When IGDB's time to beat ("hastily", the main story) is known for a game, a game
/// under the same mark counts whether or not it was played. Maru keeps no IGDB time to beat yet,
/// so the rule takes it as a function that gives none today.
/// </para>
/// </summary>
public static class GameSmartCollections
{
    /// <summary>The fewest games a smart collection's row needs: fewer, and it is left out (the
    /// filter still has it).</summary>
    public const int MinimumGames = 3;

    /// <summary>Short games: under this much play, or this long to beat.</summary>
    public static readonly TimeSpan ShortUnder = TimeSpan.FromHours(10);

    /// <summary>Recently played: within this long of now.</summary>
    public static readonly TimeSpan RecentWindow = TimeSpan.FromDays(30);

    /// <summary>The collections in the order the space and the filter sheet show them.</summary>
    public static readonly IReadOnlyList<SmartCollection> All =
        [SmartCollection.CouchCoop, SmartCollection.ShortGames, SmartCollection.RecentlyPlayed, SmartCollection.NotPlayedYet];

    /// <summary>The words a person reads: "Couch co-op", "Not played yet".</summary>
    public static string Name(SmartCollection c) => c switch
    {
        SmartCollection.CouchCoop => "Couch co-op",
        SmartCollection.ShortGames => "Short games",
        SmartCollection.RecentlyPlayed => "Recently played",
        SmartCollection.NotPlayedYet => "Not played yet",
        _ => c.ToString(),
    };

    /// <summary>
    /// The Steam store categories that mean "plays on one screen with others": local co-op and
    /// shared or split screen (Steam's ids 24, 37 and 39, by their names now and before).
    /// </summary>
    public static readonly IReadOnlySet<string> CouchCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Shared/Split Screen", "Shared/Split Screen Co-op", "Shared/Split Screen PvP",
        "Local Co-op", "Local Multi-Player", "Local PvP", "Split Screen",
    };

    /// <summary>Plays on one screen with others, by the store's categories.</summary>
    public static bool IsCouchCoop(Game g) => g.Info.Categories?.Any(CouchCategories.Contains) == true;

    /// <summary>Short to beat (see the class notes).</summary>
    public static bool IsShort(Game g, GameMark mark, Func<Game, TimeSpan?>? timeToBeat = null)
    {
        if (timeToBeat?.Invoke(g) is { } beat && beat > TimeSpan.Zero) return beat < ShortUnder;
        return mark.Completion is CompletionStatus.Beaten or CompletionStatus.Completed
            && g.TotalPlayTime > TimeSpan.Zero && g.TotalPlayTime < ShortUnder;
    }

    /// <summary>Played within <see cref="RecentWindow"/> of <paramref name="nowUtc"/>.</summary>
    public static bool IsRecent(Game g, DateTime nowUtc) => g.LastPlayedUtc is { } last && nowUtc - last <= RecentWindow;

    /// <summary>Never played, or marked Not played (<see cref="GameMarks.StatusOf"/>).</summary>
    public static bool IsNotPlayed(Game g, GameMark mark) => GameMarks.StatusOf(g, mark) == CompletionStatus.NotPlayed;

    /// <summary>Whether a game is in a collection.</summary>
    public static bool Holds(SmartCollection c, Game g, GameMark mark, DateTime nowUtc, Func<Game, TimeSpan?>? timeToBeat = null) => c switch
    {
        SmartCollection.CouchCoop => IsCouchCoop(g),
        SmartCollection.ShortGames => IsShort(g, mark, timeToBeat),
        SmartCollection.RecentlyPlayed => IsRecent(g, nowUtc),
        SmartCollection.NotPlayedYet => IsNotPlayed(g, mark),
        _ => false,
    };

    /// <summary>The order a collection's games come in: most recent first, newest first, else A to
    /// Z.</summary>
    public static GameSortOrder Order(SmartCollection c) => c switch
    {
        SmartCollection.RecentlyPlayed => GameSortOrder.Recent,
        SmartCollection.NotPlayedYet => GameSortOrder.RecentlyAdded,
        _ => GameSortOrder.Name,
    };

    /// <summary>A collection's games among those shown (installed, not hidden), in its order.</summary>
    public static IReadOnlyList<Game> Games(SmartCollection c, IEnumerable<Game> games, IReadOnlyDictionary<string, GameMark>? marks, DateTime nowUtc,
        Func<Game, TimeSpan?>? timeToBeat = null) =>
        GameBrowse.Sort(games.Where(g => g.Installed && !g.IsHidden && Holds(c, g, GameMarks.Of(marks, g.Id), nowUtc, timeToBeat)), Order(c), marks);
}

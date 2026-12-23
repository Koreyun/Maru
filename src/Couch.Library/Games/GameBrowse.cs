using System.Globalization;
using Couch.Library.Data;

namespace Couch.Library.Games;

/// <summary>How the games grid is ordered (the sort sheet). Saved by name, so never rename.</summary>
public enum GameSortOrder
{
    /// <summary>Most recently played first; never played last, A to Z.</summary>
    Recent,
    /// <summary>A to Z.</summary>
    Name,
    /// <summary>Most play time first, then A to Z.</summary>
    MostPlayed,
    /// <summary>Newest in the library first, then A to Z.</summary>
    RecentlyAdded,
    /// <summary>Your rating, most stars first; games you have not rated last; then A to Z.</summary>
    Rating,
}

/// <summary>Which games the grid shows (the filter sheet). Every part narrows; the default shows every installed, unhidden game.</summary>
public sealed record GameFilter
{
    /// <summary>Only games a store has installed now. Off also shows games kept for their history.</summary>
    public bool InstalledOnly { get; init; } = true;

    public GameStore? Store { get; init; }

    public string? Genre { get; init; }

    public bool FavouritesOnly { get; init; }

    /// <summary>Also show hidden games and the apps Maru hides by itself.</summary>
    public bool ShowHidden { get; init; }

    /// <summary>Only the games in one collection (opened from its row; not remembered).</summary>
    public long? CollectionId { get; init; }

    /// <summary>Only games with this completion status (<see cref="GameMarks.StatusOf"/>: Not played also finds untouched games).</summary>
    public CompletionStatus? Completion { get; init; }

    /// <summary>Only the games in one of Maru's own collections (Couch co-op, Short games...: <see cref="GameSmartCollections"/>).</summary>
    public SmartCollection? Smart { get; init; }

    /// <summary>Only games that are not installed. Wins over <see cref="InstalledOnly"/>.</summary>
    public bool NotInstalledOnly { get; init; }

    /// <summary>How many choices narrow the grid beyond the default (the filter chip's count).</summary>
    public int Narrowing => (InstalledOnly ? 0 : 1) + (Store is null ? 0 : 1) + (Genre is null ? 0 : 1) + (FavouritesOnly ? 1 : 0)
        + (ShowHidden ? 1 : 0) + (CollectionId is null ? 0 : 1) + (Completion is null ? 0 : 1) + (Smart is null ? 0 : 1) + (NotInstalledOnly ? 1 : 0);
}

/// <summary>A sort and a filter: what the games grid shows and how. <see cref="Encode"/> is what views.json keeps.</summary>
public sealed record GameView(GameSortOrder Sort, GameFilter Filter)
{
    public static readonly GameView Default = new(GameSortOrder.Name, new GameFilter());

    /// <summary>The name ViewMemory keeps the games grid's choice under.</summary>
    public const string MemoryKey = "games";

    /// <summary>"sort=Recent;installed=1;store=Steam;genre=Action;favourites=0;hidden=0". The collection is not kept: it is where you came from, not a choice.</summary>
    public string Encode()
    {
        var parts = new List<string>
        {
            "sort=" + Sort,
            "installed=" + (Filter.InstalledOnly ? "1" : "0"),
            "favourites=" + (Filter.FavouritesOnly ? "1" : "0"),
            "hidden=" + (Filter.ShowHidden ? "1" : "0"),
        };
        if (Filter.Store is { } store) parts.Add("store=" + store);
        if (Filter.Genre is { } genre) parts.Add("genre=" + Uri.EscapeDataString(genre));
        if (Filter.Completion is { } completion) parts.Add("completion=" + completion);
        if (Filter.Smart is { } smart) parts.Add("smart=" + smart);
        if (Filter.NotInstalledOnly) parts.Add("notinstalled=1");
        return string.Join(';', parts);
    }

    /// <summary>The view a saved text describes; anything unknown or unreadable falls back to the default's part.</summary>
    public static GameView Decode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Default;
        var sort = Default.Sort;
        var filter = new GameFilter();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string key = part[..eq], value = part[(eq + 1)..];
            switch (key)
            {
                case "sort" when Enum.TryParse<GameSortOrder>(value, out var s) && Enum.IsDefined(s): sort = s; break;
                case "installed": filter = filter with { InstalledOnly = value != "0" }; break;
                case "favourites": filter = filter with { FavouritesOnly = value == "1" }; break;
                case "hidden": filter = filter with { ShowHidden = value == "1" }; break;
                case "store" when Enum.TryParse<GameStore>(value, out var st) && Enum.IsDefined(st): filter = filter with { Store = st }; break;
                case "genre" when value.Length > 0: filter = filter with { Genre = Uri.UnescapeDataString(value) }; break;
                case "completion" when Enum.TryParse<CompletionStatus>(value, out var cs) && Enum.IsDefined(cs): filter = filter with { Completion = cs }; break;
                case "smart" when Enum.TryParse<SmartCollection>(value, out var sc) && Enum.IsDefined(sc): filter = filter with { Smart = sc }; break;
                case "notinstalled": filter = filter with { NotInstalledOnly = value == "1" }; break;
            }
        }
        return new GameView(sort, filter);
    }
}

/// <summary>
/// The games grid's sort and filter, and the Games space's rows. Pure: from a snapshot of the
/// library, so every rule is tested without a window.
/// </summary>
public static class GameBrowse
{
    public static readonly StringComparer NameOrder = StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true);

    /// <summary>The games a view shows, in its order.</summary>
    /// <param name="marks">The person's completion and rating by game id (the Completion filter and the Rating sort); none when null.</param>
    /// <param name="nowUtc">The time, for the Recently played collection; now when null.</param>
    public static IReadOnlyList<Game> Apply(IEnumerable<Game> games, GameView view, IReadOnlyList<GameCollection>? collections = null,
        IReadOnlyDictionary<string, GameMark>? marks = null, DateTime? nowUtc = null)
    {
        var f = view.Filter;
        var shown = games.Where(g => (f.NotInstalledOnly ? !g.Installed : !f.InstalledOnly || g.Installed) && (f.ShowHidden || !g.IsHidden));
        if (f.FavouritesOnly) shown = shown.Where(g => g.Favourite);
        if (f.Store is { } store) shown = shown.Where(g => g.Store == store);
        if (f.Genre is { } genre) shown = shown.Where(g => g.Genres.Contains(genre, StringComparer.OrdinalIgnoreCase));
        if (f.CollectionId is { } id)
        {
            var collection = collections?.FirstOrDefault(c => c.Id == id);
            shown = collection is null ? [] : shown.Where(g => collection.Contains(g.Id));
        }
        if (f.Completion is { } completion) shown = shown.Where(g => GameMarks.StatusOf(g, GameMarks.Of(marks, g.Id)) == completion);
        if (f.Smart is { } smart)
        {
            var now = nowUtc ?? DateTime.UtcNow;
            shown = shown.Where(g => GameSmartCollections.Holds(smart, g, GameMarks.Of(marks, g.Id), now));
        }
        return Sort(shown, view.Sort, marks);
    }

    public static IReadOnlyList<Game> Sort(IEnumerable<Game> games, GameSortOrder sort, IReadOnlyDictionary<string, GameMark>? marks = null) => sort switch
    {
        GameSortOrder.Recent => [.. games.OrderBy(g => g.LastPlayedUtc is null ? 1 : 0).ThenByDescending(g => g.LastPlayedUtc).ThenBy(g => g.Name, NameOrder)],
        GameSortOrder.MostPlayed => [.. games.OrderByDescending(g => g.TotalPlayTime).ThenBy(g => g.Name, NameOrder)],
        GameSortOrder.RecentlyAdded => [.. games.OrderByDescending(g => g.AddedUtc).ThenBy(g => g.Name, NameOrder)],
        GameSortOrder.Rating => [.. games.OrderByDescending(g => GameMarks.Of(marks, g.Id).Rating ?? 0).ThenBy(g => g.Name, NameOrder).ThenBy(g => g.Id, StringComparer.Ordinal)],
        _ => [.. games.OrderBy(g => g.Name, NameOrder).ThenBy(g => g.Id, StringComparer.Ordinal)],
    };

    private static bool InView(Game g, GameFilter? f) =>
        f is null ? g.Installed : f.NotInstalledOnly ? !g.Installed : !f.InstalledOnly || g.Installed;

    /// <summary>
    /// The stores among the games a grid could show (the Store filter's choices), in the enum's
    /// order: the installed ones, or with <paramref name="view"/> those its Installed choice lets through.
    /// </summary>
    public static IReadOnlyList<GameStore> Stores(IEnumerable<Game> games, GameFilter? view = null) =>
        [.. games.Where(g => InView(g, view) && !g.IsHidden).Select(g => g.Store).Distinct().Order()];

    /// <summary>
    /// The genres among the games (the Genre filter's choices, and the space's genre rows): most
    /// games first, then A to Z. Software genres are left out (those apps are hidden anyway).
    /// </summary>
    public static IReadOnlyList<string> Genres(IEnumerable<Game> games, GameFilter? view = null) =>
        [.. games.Where(g => InView(g, view) && !g.IsHidden)
            .SelectMany(g => g.Genres.Distinct(StringComparer.OrdinalIgnoreCase))
            .Where(x => !GameKind.SoftwareGenres.Contains(x))
            .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => x.Count()).ThenBy(x => x.Key, NameOrder)
            .Select(x => x.Key)];

    // ---- the Games space's rows ----

    /// <summary>Most games in a row; a longer row ends with a See all tile that opens the grid on the row's view.</summary>
    public const int RowLimit = 20;

    /// <summary>How many games Continue playing holds (as Home's row).</summary>
    public const int ContinuePlayingCount = 10;

    /// <summary>At most this many genre rows, so the space stays a short page (the grid's Genre filter has them all).</summary>
    public const int MaxGenreRows = 4;

    /// <summary>A genre gets a row only with at least this many games.</summary>
    public const int GenreRowMinimum = 2;

    /// <summary>
    /// The Games space, top to bottom: Continue playing, Recently added, Favourites, the
    /// person's collections, Maru's own collections (Couch co-op, Short games, Recently played,
    /// Not played yet: each with at least <see cref="GameSmartCollections.MinimumGames"/>, and
    /// Recently played only when it holds more than Continue playing shows), Installed (A to Z),
    /// then a row per store (only when there is more than one, else it would repeat Installed)
    /// and the biggest genres. Empty rows are left out. Each row knows the grid view its See all opens.
    /// </summary>
    /// <param name="marks">Completion per game (Short games, Not played yet); none when null.</param>
    /// <param name="nowUtc">The time (Recently played); without it the smart collections are left out.</param>
    public static IReadOnlyList<GameRow> SpaceRows(IReadOnlyList<Game> games, IReadOnlyList<GameCollection> collections,
        IReadOnlyDictionary<string, GameMark>? marks = null, DateTime? nowUtc = null)
    {
        var visible = games.Where(g => g.Installed && !g.IsHidden).ToList();
        var rows = new List<GameRow>();
        void Add(GameRowKind kind, IReadOnlyList<Game> list, GameView view, string? label = null, int limit = RowLimit)
        {
            if (list.Count == 0) return;
            bool more = list.Count > limit;
            rows.Add(new GameRow(kind, label, more ? [.. list.Take(limit)] : list, view, list.Count));
        }
        var played = Sort(visible.Where(g => g.LastPlayedUtc is not null), GameSortOrder.Recent);
        Add(GameRowKind.ContinuePlaying, played, new GameView(GameSortOrder.Recent, new GameFilter()), limit: ContinuePlayingCount);
        Add(GameRowKind.RecentlyAdded, Sort(visible, GameSortOrder.RecentlyAdded), new GameView(GameSortOrder.RecentlyAdded, new GameFilter()));
        Add(GameRowKind.Favourites, Sort(visible.Where(g => g.Favourite), GameSortOrder.Name), new GameView(GameSortOrder.Name, new GameFilter { FavouritesOnly = true }));
        foreach (var c in collections)
        {
            var members = c.GameIds.Select(id => visible.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase))).OfType<Game>().ToList();
            Add(GameRowKind.Collection, members, new GameView(GameSortOrder.Name, new GameFilter { CollectionId = c.Id }), c.Name);
        }
        if (nowUtc is { } now)
        {
            foreach (var smart in GameSmartCollections.All)
            {
                var list = GameSmartCollections.Games(smart, visible, marks, now);
                if (list.Count < GameSmartCollections.MinimumGames) continue;
                // Recently played that fits in Continue playing would only repeat it.
                if (smart == SmartCollection.RecentlyPlayed && list.Count <= ContinuePlayingCount) continue;
                Add(GameRowKind.Smart, list, new GameView(GameSmartCollections.Order(smart), new GameFilter { Smart = smart }), smart.ToString());
            }
        }
        Add(GameRowKind.Installed, Sort(visible, GameSortOrder.Name), GameView.Default);
        var stores = Stores(visible);
        if (stores.Count > 1)
            foreach (var store in stores)
                Add(GameRowKind.Store, Sort(visible.Where(g => g.Store == store), GameSortOrder.Name), new GameView(GameSortOrder.Name, new GameFilter { Store = store }), store.ToString());
        foreach (var genre in Genres(visible).Take(MaxGenreRows))
        {
            var list = Sort(visible.Where(g => g.Genres.Contains(genre, StringComparer.OrdinalIgnoreCase)), GameSortOrder.Name);
            if (list.Count >= GenreRowMinimum)
                Add(GameRowKind.Genre, list, new GameView(GameSortOrder.Name, new GameFilter { Genre = genre }), genre);
        }
        return rows;
    }
}

/// <summary>
/// "Surprise me" (a tile at the end of Continue playing, and the quick menu's Go to): one game at random.
/// Never a hidden game or an app that is not a game; installed games that can be started come
/// first; games you completed or gave up on step aside while there are others; and the last few
/// picks are not picked again while anything else is left (never the very last one twice, unless
/// it is the only game). Uniform among what is left. Pure: the caller keeps the recent picks.
/// </summary>
public static class GameSurprise
{
    /// <summary>How many recent picks are avoided.</summary>
    public const int Memory = 5;

    /// <summary>The games a pick is drawn from (equally likely), after every preference above.</summary>
    public static IReadOnlyList<Game> Candidates(IEnumerable<Game> games, IReadOnlyList<string> recent, IReadOnlyDictionary<string, GameMark>? marks = null)
    {
        var eligible = games.Where(g => !g.IsHidden && !g.IsSoftware).ToList();
        List<Game> pool = [.. eligible.Where(g => g.Installed && !g.Launch.IsEmpty)];
        if (pool.Count == 0) pool = eligible;
        pool = Prefer(pool, g => GameMarks.Of(marks, g.Id).Completion is not (CompletionStatus.Completed or CompletionStatus.Abandoned));
        var avoid = new HashSet<string>(recent.Take(Memory), StringComparer.OrdinalIgnoreCase);
        var fresh = pool.Where(g => !avoid.Contains(g.Id)).ToList();
        if (fresh.Count > 0) return fresh;
        // Everything left was picked lately: anything but the very last pick.
        return recent.Count > 0 ? Prefer(pool, g => !string.Equals(g.Id, recent[0], StringComparison.OrdinalIgnoreCase)) : pool;
    }

    /// <summary>One game, or null when there is none to pick.</summary>
    public static Game? Pick(IEnumerable<Game> games, IReadOnlyList<string> recent, Random random, IReadOnlyDictionary<string, GameMark>? marks = null)
    {
        var candidates = Candidates(games, recent, marks);
        return candidates.Count == 0 ? null : candidates[random.Next(candidates.Count)];
    }

    /// <summary>The recent picks with this one first, at most <see cref="Memory"/>.</summary>
    public static IReadOnlyList<string> Remember(IReadOnlyList<string> recent, string id) =>
        [id, .. recent.Where(r => !string.Equals(r, id, StringComparison.OrdinalIgnoreCase)).Take(Memory - 1)];

    /// <summary>The recent picks as views.json keeps them (one id per line), and back.</summary>
    public static string Encode(IReadOnlyList<string> recent) => string.Join('\n', recent);

    public static IReadOnlyList<string> Decode(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(Memory)];

    /// <summary>The name views.json keeps the recent picks under.</summary>
    public const string MemoryKey = "games.surprise";

    private static List<Game> Prefer(List<Game> pool, Func<Game, bool> rule)
    {
        var kept = pool.Where(rule).ToList();
        return kept.Count > 0 ? kept : pool;
    }
}

public enum GameRowKind { ContinuePlaying, RecentlyAdded, Favourites, Collection, Installed, Store, Genre, Smart }

/// <summary>
/// One row of the Games space. <paramref name="Label"/> is the collection's name, the store
/// (its enum name), the genre, or the smart collection (its enum name); the screen words the title. <paramref name="Total"/> counts
/// the games the row stands for: more than <see cref="Games"/> holds means a See all tile.
/// </summary>
public sealed record GameRow(GameRowKind Kind, string? Label, IReadOnlyList<Game> Games, GameView SeeAll, int Total)
{
    public bool More => Total > Games.Count;
}

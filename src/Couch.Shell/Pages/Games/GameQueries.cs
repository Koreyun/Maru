using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Library.Games;

namespace Couch.Shell.Pages.Games;

public enum GameSort
{
    /// <summary>A to Z.</summary>
    Name,
    /// <summary>Most recently played first; never played last, A to Z.</summary>
    RecentlyPlayed,
}

/// <summary>
/// Which games a screen shows, in which order. Games a store no longer has installed are never
/// shown (their history is kept in the library); hidden games only when asked for.
/// </summary>
public static class GameQueries
{
    public static readonly StringComparer NameOrder = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, ignoreCase: true);

    /// <summary>How many games the "Continue playing" row holds.</summary>
    public const int ContinuePlayingCount = 10;

    public static IEnumerable<Game> Visible(IEnumerable<Game> games, bool includeHidden = false) =>
        games.Where(g => g.Installed && (includeHidden || !g.IsHidden));

    public static IReadOnlyList<Game> Sorted(IEnumerable<Game> games, GameSort sort) => sort switch
    {
        GameSort.RecentlyPlayed => [.. games
            .OrderBy(g => g.LastPlayedUtc is null ? 1 : 0)
            .ThenByDescending(g => g.LastPlayedUtc)
            .ThenBy(g => g.Name, NameOrder)],
        _ => [.. games.OrderBy(g => g.Name, NameOrder).ThenBy(g => g.Id, StringComparer.Ordinal)],
    };

    /// <summary>Played before, most recent first.</summary>
    public static IReadOnlyList<Game> ContinuePlaying(IEnumerable<Game> games) =>
        [.. Visible(games).Where(g => g.LastPlayedUtc is not null)
            .OrderByDescending(g => g.LastPlayedUtc).ThenBy(g => g.Name, NameOrder)
            .Take(ContinuePlayingCount)];

    /// <summary>Newest in the library first (then A to Z); hidden games and apps that are not games are left out.</summary>
    public static IReadOnlyList<Game> RecentlyAdded(IEnumerable<Game> games) =>
        [.. Visible(games).OrderByDescending(g => g.AddedUtc).ThenBy(g => g.Name, NameOrder)];

    public static IReadOnlyList<Game> AllByName(IEnumerable<Game> games) => Sorted(Visible(games), GameSort.Name);
}

/// <summary>Which of a game's local images each place uses. Null means the design system's no-artwork look.</summary>
public static class GameArt
{
    /// <summary>The 2:3 grid tile: the store's cover.</summary>
    public static string? Cover(Game g) => Existing(g.Artwork.Cover);

    /// <summary>The 16:9 tile: the wide hero art (sharp at 4K), else the store's header.</summary>
    public static string? Wide(Game g) => Existing(g.Artwork.Hero) ?? Existing(g.Artwork.Header);

    /// <summary>The game's logo (transparent art with its name), shown in place of the name on the shelf.</summary>
    public static string? Logo(Game g) => Existing(g.Artwork.Logo);

    /// <summary>
    /// The logo set over a 16:9 tile's art (visual upgrade 2), or null: only over the hero, which is
    /// clean art; a store header already has the name painted in, so it keeps the typed one.
    /// </summary>
    public static string? WideLogo(Game g) => Existing(g.Artwork.Hero) is not null ? Logo(g) : null;

    /// <summary>The top shelf and the details page backdrop: the hero, else the header, else the cover.</summary>
    public static string? Shelf(Game g) => Existing(g.Artwork.Hero) ?? Existing(g.Artwork.Header) ?? Existing(g.Artwork.Cover);

    /// <summary>
    /// Home's full-screen picture: the game's first screenshot (it is wide, sharp and shows the
    /// game), else its hero; with neither, the header or cover, which is too small and is shown
    /// blurred (<c>Soft</c>).
    /// </summary>
    public static (string? Path, bool Soft) Backdrop(Game g) =>
        (Screenshots(g) is { Count: > 0 } shots ? shots[0] : Existing(g.Artwork.Hero)) is { } sharp ? (sharp, false)
        : (Existing(g.Artwork.Cover) ?? Existing(g.Artwork.Header), true);

    /// <summary>Screenshots on this PC, in the store's order.</summary>
    public static System.Collections.Generic.IReadOnlyList<string> Screenshots(Game g) =>
        [.. g.Info.Screenshots.Select(Existing).OfType<string>()];

    /// <summary>Only local files are used: a URL that was never cached, or a file deleted since, counts as missing.</summary>
    private static string? Existing(string? path) =>
        !string.IsNullOrWhiteSpace(path) && !path.Contains("://", StringComparison.Ordinal) && Exists(path) ? path : null;

    /// <summary>
    /// How long a file seen on disk is taken to be there without asking Windows again. Building
    /// the Games space asked about each game's hero two or three times and its logo twice, at 0.2
    /// to 0.4 ms an ask on the desk PC (Steam's library cache): 13 to 18 ms of a 45 ms tab switch
    /// with 16 games, more with more games. Only files found are remembered, so art that arrives
    /// shows at once; a file deleted is noticed within this time (until then its tile decodes
    /// nothing and shows the no-artwork look, as for a broken file).
    /// </summary>
    public static readonly TimeSpan SeenFor = TimeSpan.FromSeconds(30);

    private const int SeenMax = 20_000;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> Seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The clock for <see cref="SeenFor"/>, in milliseconds (tests move it).</summary>
    public static Func<long> Clock { get; set; } = () => Environment.TickCount64;

    /// <summary>Asks of the disk so far (tests check the asks are saved).</summary>
    public static int DiskAsks => System.Threading.Volatile.Read(ref _diskAsks);
    private static int _diskAsks;

    private static bool Exists(string path)
    {
        long now = Clock();
        if (Seen.TryGetValue(path, out long at) && now - at < (long)SeenFor.TotalMilliseconds) return true;
        System.Threading.Interlocked.Increment(ref _diskAsks);
        if (!System.IO.File.Exists(path)) { Seen.TryRemove(path, out _); return false; }
        if (Seen.Count >= SeenMax) Seen.Clear();
        Seen[path] = now;
        return true;
    }
}

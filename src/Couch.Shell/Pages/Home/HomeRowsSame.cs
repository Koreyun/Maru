using System.Collections.Generic;
using System.Linq;
using Couch.Shell.Pages.Media;

namespace Couch.Shell.Pages.Home;

/// <summary>
/// Whether two builds of Home's rows would show and do the same. The films library says it changed
/// for each batch of logos, for each answer from a Plex server and for each scan, and few of those
/// touch the covers Home shows; building the rows again held the interface thread for 70 to 190 ms
/// each time (the owner's logs to 2026-12-17: 115 times for logos alone).
/// </summary>
public static class HomeRowsSame
{
    public static bool Same(IReadOnlyList<HomeRow> a, IReadOnlyList<HomeRow> b) =>
        a.Count == b.Count && a.Zip(b).All(p => Same(p.First, p.Second));

    private static bool Same(HomeRow a, HomeRow b) =>
        a.Title == b.Title && a.Space == b.Space && a.More == b.More
        // The games are records of one library read: the same objects until it changes.
        && a.Games.SequenceEqual(b.Games) && a.Apps.SequenceEqual(b.Apps) && a.Wishlist.SequenceEqual(b.Wishlist)
        && a.Films.Count == b.Films.Count && a.Films.Zip(b.Films).All(p => Same(p.First, p.Second))
        && a.Continue.Count == b.Continue.Count && a.Continue.Zip(b.Continue).All(p =>
            p.First.About == p.Second.About && Equals(p.First.Game, p.Second.Game) && Same(p.First.Film, p.Second.Film));

    /// <summary>All a film's cover shows, and where A and X lead.</summary>
    private static bool Same(HomeFilm? a, HomeFilm? b) =>
        a is null || b is null ? ReferenceEquals(a, b)
            : SameTarget(a.Target, b.Target) && SameTarget(a.DetailsTarget, b.DetailsTarget) && SameTarget(a.WatchTarget, b.WatchTarget)
              && (a with { Target = null, DetailsTarget = null, WatchTarget = null }) == (b with { Target = null, DetailsTarget = null, WatchTarget = null });

    // SetWatched holds a list, which a record compares by reference.
    private static bool SameTarget(object? a, object? b) =>
        a is SetWatched x && b is SetWatched y ? x.Watched == y.Watched && x.FileIds.SequenceEqual(y.FileIds) : Equals(a, b);
}

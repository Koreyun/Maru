namespace Couch.Media.Playback;

/// <summary>
/// Shuffle a show, as Plex's and Netflix's Shuffle Play do: episodes in a random order, each once.
/// Only regular episodes with a file count (specials are left out, as Up next leaves them out);
/// a multi-episode file is one play. When every one has played, a new round starts, never with
/// the one that just played (unless it is the only one).
/// </summary>
public static class ShuffleEpisodes
{
    /// <summary>
    /// The next episode of a shuffle that has played the files in <paramref name="played"/>
    /// (the last one is playing now), or null when the show has no regular episode with a file.
    /// </summary>
    public static EpisodeState? Pick(IEnumerable<EpisodeState> episodes, IReadOnlyList<long> played, Random random)
    {
        // One per file, in show order so a seeded pick is repeatable.
        var files = episodes
            .Where(e => e.FileId is not null && !e.IsSpecial)
            .OrderBy(e => e.Season).ThenBy(e => e.Number)
            .DistinctBy(e => e.FileId)
            .ToList();
        if (files.Count == 0) return null;

        var seen = played.ToHashSet();
        var left = files.Where(e => !seen.Contains(e.FileId!.Value)).ToList();
        if (left.Count == 0)
        {
            // A new round: everything again, but not the one that just played.
            long? now = played.Count > 0 ? played[^1] : null;
            left = files.Where(e => e.FileId != now).ToList();
            if (left.Count == 0) left = files;
        }
        return left[random.Next(left.Count)];
    }

    /// <summary>
    /// The files played in this round once <paramref name="next"/> starts. <see cref="Pick"/> only
    /// gives one already played when a new round begins, so the round starts over from it.
    /// </summary>
    public static IReadOnlyList<long> After(IReadOnlyList<long> played, long next) =>
        played.Contains(next) ? [next] : [.. played, next];
}

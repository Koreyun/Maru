using Couch.Media.Data;

namespace Couch.Media.Playback;

/// <summary>One episode with its file and where its playback stands.</summary>
public sealed record EpisodeState(int Season, int Number, long? FileId, PlayState State)
{
    public bool IsSpecial => Season == 0;
}

/// <summary>
/// Which episode comes next. Episodes are in season then episode order, across seasons.
/// Specials (season 0) are not stepped into from a regular season, but one special leads to
/// the next. Episodes without a file are skipped, and so are the other episodes of the same
/// multi-episode file ("S01E02E03" is one play).
/// </summary>
public static class NextEpisode
{
    /// <summary>The episode to play after (<paramref name="season"/>, <paramref name="number"/>), or null at the end of the show.</summary>
    public static EpisodeState? After(IEnumerable<EpisodeState> episodes, int season, int number)
    {
        var list = Ordered(episodes);
        var current = list.FirstOrDefault(e => e.Season == season && e.Number == number);
        long? currentFile = current?.FileId;
        bool fromSpecial = season == 0;

        return list.FirstOrDefault(e =>
            e.FileId is not null
            && (e.Season, e.Number).CompareTo((season, number)) > 0
            && (currentFile is null || e.FileId != currentFile)
            && (fromSpecial ? e.IsSpecial : !e.IsSpecial));
    }

    /// <summary>
    /// What "continue watching" should open for a show: an episode stopped part-way, else the
    /// first unwatched episode after the one watched last, else the first unwatched regular
    /// episode, else null (everything watched). An episode only opened for a moment, or marked
    /// unwatched since, was not "played" here: it is neither stepped past nor carried on from.
    /// </summary>
    public static EpisodeState? UpNext(IEnumerable<EpisodeState> episodes)
    {
        var list = Ordered(episodes).Where(e => e.FileId is not null).ToList();
        if (list.Count == 0) return null;

        var inProgress = list.Where(e => e.State.ResumeSeconds is not null && e.State.LastPlayedUtc is not null)
            .MaxBy(e => e.State.LastPlayedUtc);
        var lastPlayed = list.Where(e => e.State.LastPlayedUtc is not null && (e.State.Watched || e.State.ResumeSeconds is not null)).MaxBy(e => e.State.LastPlayedUtc);
        if (inProgress is not null && inProgress == lastPlayed) return inProgress;

        if (lastPlayed is not null)
        {
            for (var next = After(list, lastPlayed.Season, lastPlayed.Number); next is not null; next = After(list, next.Season, next.Number))
            {
                if (!next.State.Watched) return next;
            }
        }

        return list.FirstOrDefault(e => !e.IsSpecial && !e.State.Watched)
            ?? inProgress
            ?? list.FirstOrDefault(e => !e.State.Watched);
    }

    private static List<EpisodeState> Ordered(IEnumerable<EpisodeState> episodes) =>
        episodes.OrderBy(e => e.Season).ThenBy(e => e.Number).ToList();
}

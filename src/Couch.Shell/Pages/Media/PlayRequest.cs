using System;
using System.Globalization;
using System.Linq;
using Couch.Media.Data;
using Couch.Media.Playback;

namespace Couch.Shell.Pages.Media;

/// <summary>One file to play, where from, and what it is (for the overlay and for what comes next).</summary>
public sealed record PlayRequest(long FileId, string Path, string Title, string? Subtitle, TimeSpan? StartAt)
{
    /// <summary>The film this is a part of, or null.</summary>
    public long? FilmId { get; init; }

    /// <summary>
    /// The film's id for its Picture and sound (WatchRows.StableId): FilmId is the row that speaks
    /// for the film and changes when another version is matched online. Null: FilmId.
    /// </summary>
    public long? ProfileFilmId { get; init; }

    /// <summary>The show and episode this is, or null.</summary>
    public long? ShowId { get; init; }
    public int Season { get; init; }
    public int Episode { get; init; }

    /// <summary>What the player's Info panel says about it (the tvOS swipe-down Info tab).</summary>
    public PlayInfo Info { get; init; } = PlayInfo.None;

    /// <summary>
    /// A file streamed from a server (Plex, Pages/Plex): its path is a web address. It has a
    /// resume point, watched mark and next episode like any other, but no file here for subtitle
    /// lookups, scrub thumbnails, the intro finder or the per-file memory (its id lasts only while
    /// the shell runs).
    /// </summary>
    public bool IsRemote => IsRemotePath(Path);

    public static bool IsRemotePath(string? path) =>
        path is not null && (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    /// <summary>A file outside the library (a film's trailer): no resume point, watched mark, memory
    /// or next.</summary>
    public bool IsExtra { get; init; }

    /// <summary>
    /// Shuffle a show (ShuffleShows): the files this shuffle has played in its round, this one
    /// last, so Up next is another random episode (<see cref="ShuffleEpisodes"/>); null: not shuffled.
    /// </summary>
    public System.Collections.Generic.IReadOnlyList<long>? Shuffled { get; init; }

    /// <summary>A film's trailer (<see cref="Trailers.Find"/>), played in the same player, from the
    /// start.</summary>
    public static PlayRequest ForTrailer(FilmItem film, string path) =>
        new(0, path, film.Title, "Trailer", null) { IsExtra = true, Info = new PlayInfo(film.Year, null, null, film.Overview) };

    public static PlayRequest ForFilm(FilmItem film, MediaFile file, TimeSpan? startAt)
    {
        int index = film.Files.ToList().FindIndex(f => f.Id == file.Id);
        string? part = film.Files.Count > 1 ? $"Part {index + 1} of {film.Files.Count}" : film.Year?.ToString(CultureInfo.InvariantCulture);
        return new PlayRequest(file.Id, file.Path, film.Title, part, startAt)
        {
            FilmId = film.Id,
            ProfileFilmId = WatchRows.StableId(film),
            Info = new PlayInfo(film.Year, film.Extras.RuntimeMinutes, film.Extras.Certification?.Badge, film.Overview),
        };
    }

    public static PlayRequest ForEpisode(ShowItem show, EpisodeItem e, TimeSpan? startAt) =>
        new(e.FileId!.Value, e.Path!, show.Title, MediaText.EpisodeLine(e), startAt)
        {
            ShowId = show.Id, Season = e.Season, Episode = e.Number,
            // The episode's own synopsis; the show's when the episode has none. The show's
            // certification and episode length.
            Info = new PlayInfo(e.Aired?.Year ?? show.Year, show.Extras.RuntimeMinutes, show.Extras.Certification?.Badge, e.Overview ?? show.Overview),
        };
}

/// <summary>The facts the Info panel shows: year, length, certification badge and synopsis; any may
/// be missing.</summary>
public sealed record PlayInfo(int? Year, int? RuntimeMinutes, string? Certification, string? Overview)
{
    public static readonly PlayInfo None = new(null, null, null, null);
}


/// <summary>
/// What plays after a file: the next part of a stacked film, or the next episode of the show
/// (<see cref="NextEpisode.After"/>). The next one starts where it was stopped, if it was.
/// </summary>
public static class PlayQueue
{
    public static PlayRequest? After(IMediaLibrary library, PlayRequest current, PlaybackRules rules, Random? random = null)
    {
        // Shuffle a show: another random episode not yet played in this round, from its start.
        if (current is { Shuffled: { } played, ShowId: { } shuffledShow })
            return library.Show(shuffledShow) is { } shown ? Shuffle(shown, played, random ?? Random.Shared) : null;

        if (current.FilmId is { } filmId && library.Film(filmId) is { } film)
        {
            // The next part of the version playing (a film with several versions plays on in the one chosen).
            var version = film.Versions.FirstOrDefault(v => v.Files.Any(f => f.Id == current.FileId));
            if (version is null) return null;
            int i = version.Files.ToList().FindIndex(f => f.Id == current.FileId);
            if (i + 1 >= version.Files.Count) return null;
            var next = version.Files[i + 1];
            return PlayRequest.ForFilm(film with { Files = version.Files }, next, rules.ResumeAt(library.GetPlayState(next.Id)));
        }
        if (current.ShowId is { } showId && library.Show(showId) is { } show)
        {
            var state = NextEpisode.After(show.Episodes.Select(e => e.ToState()), current.Season, current.Episode);
            if (state is null || show.Episode(state.Season, state.Number) is not { FileId: not null, Path: not null } e) return null;
            return PlayRequest.ForEpisode(show, e, rules.ResumeAt(e.State));
        }
        return null;
    }

    /// <summary>
    /// Shuffle a show (ShuffleShows): a random episode not yet played in the round
    /// <paramref name="played"/>, from its start (a shuffle is a rewatch in any order, so an old
    /// resume point is not where it begins); null when the show has no episode with a file.
    /// </summary>
    public static PlayRequest? Shuffle(ShowItem show, System.Collections.Generic.IReadOnlyList<long> played, Random random)
    {
        var state = ShuffleEpisodes.Pick(show.Episodes.Select(e => e.ToState()), played, random);
        if (state is null || show.Episode(state.Season, state.Number) is not { FileId: { } file, Path: not null } e) return null;
        return PlayRequest.ForEpisode(show, e, null) with { Shuffled = ShuffleEpisodes.After(played, file) };
    }
}

/// <summary>How times, episodes and seasons are written on the media pages.</summary>
public static class MediaText
{
    /// <summary>"4:05", "42:10", "1:02:03".</summary>
    public static string Clock(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1
            ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The X option that plays a request: "Resume from 23:41" when it picks up where it stopped,
    /// else "Play". A started film's X already said so; a started episode (its row on the show
    /// page, its tile in Continue watching) said "Play" over "Play from start".
    /// </summary>
    public static string PlayLabel(PlayRequest request) =>
        request.StartAt is { } at ? $"Resume from {Clock(at)}" : "Play";

    /// <summary>"1 h 52 min", "48 min".</summary>
    public static string Length(TimeSpan t)
    {
        int minutes = (int)Math.Round(t.TotalMinutes);
        return minutes >= 60 ? $"{minutes / 60} h {minutes % 60} min" : $"{Math.Max(1, minutes)} min";
    }

    /// <summary>
    /// IMDb's score in a meta line, named by its source as tvOS does: "IMDb 7.9". "Rated 7.9"
    /// beside the age badge ("14A") read as two ratings of the same kind.
    /// </summary>
    public static string Rated(double rating) => "IMDb " + rating.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>"With A, B and C": the leading cast (at most three), or null.</summary>
    public static string? Cast(System.Collections.Generic.IReadOnlyList<string> names)
    {
        var lead = names.Take(3).ToList();
        return lead.Count switch
        {
            0 => null,
            1 => "With " + lead[0],
            _ => "With " + string.Join(", ", lead.Take(lead.Count - 1)) + " and " + lead[^1],
        };
    }

    public static string SeasonName(int number) => number == 0 ? "Specials" : $"Season {number}";

    /// <summary>"S1 · E3 · Pilot", or "S1 · E3" without a title.</summary>
    public static string EpisodeLine(EpisodeItem e) =>
        e.Title is { Length: > 0 } t ? $"S{e.Season} · E{e.Number} · {t}" : $"S{e.Season} · E{e.Number}";

    /// <summary>The episode's own heading in its season: "3 · Pilot", or "Episode 3".</summary>
    public static string EpisodeHeading(EpisodeItem e) => e.Title is { Length: > 0 } t ? $"{e.Number} · {t}" : $"Episode {e.Number}";

    /// <summary>0 to 1 when stopped part-way and the length is known, else null.</summary>
    public static double? Progress(PlayState s) =>
        s.ResumeSeconds is { } r && s.DurationSeconds is { } d && d > 0 ? Math.Clamp(r / d, 0, 1) : null;

    /// <summary>"42 min left", or null.</summary>
    public static string? Left(PlayState s) =>
        s.ResumeSeconds is { } r && s.DurationSeconds is { } d && d > r ? $"{Length(TimeSpan.FromSeconds(d - r))} left" : null;
}

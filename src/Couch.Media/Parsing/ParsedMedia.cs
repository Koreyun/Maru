namespace Couch.Media.Parsing;

public enum MediaKind
{
    Film,
    Episode,
    /// <summary>Not a film or episode: a sample, trailer, extra, or a disc structure.</summary>
    Ignored,
}

/// <summary>What a video file's path says it is, before any online matching.</summary>
public sealed record ParsedMedia
{
    public required MediaKind Kind { get; init; }

    /// <summary>The film's title, or the show's title for an episode.</summary>
    public string Title { get; init; } = "";

    /// <summary>The film's year, or the show's year when the name carries one ("Doctor Who (2005)").</summary>
    public int? Year { get; init; }

    /// <summary>Season number for an episode; 0 = specials.</summary>
    public int? Season { get; init; }

    /// <summary>Episode numbers; more than one for a multi-episode file (S01E02E03).</summary>
    public IReadOnlyList<int> Episodes { get; init; } = [];

    public string? EpisodeTitle { get; init; }

    /// <summary>Part number of a film split over several files (cd1, disc 2, part 3).</summary>
    public int? Part { get; init; }

    /// <summary>Why the file was ignored, for the log.</summary>
    public string? IgnoreReason { get; init; }

    public bool IsSpecial => Kind == MediaKind.Episode && Season == 0;

    public override string ToString() => Kind switch
    {
        MediaKind.Film => $"film \"{Title}\"{(Year is { } y ? $" ({y})" : "")}{(Part is { } p ? $" part {p}" : "")}",
        MediaKind.Episode => $"episode \"{Title}\" S{Season:00}E{string.Join("E", Episodes.Select(e => e.ToString("00")))}" +
                             (EpisodeTitle is { Length: > 0 } t ? $" \"{t}\"" : ""),
        _ => $"ignored ({IgnoreReason})",
    };
}

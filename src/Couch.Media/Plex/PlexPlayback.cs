using Couch.Media.Data;

namespace Couch.Media.Plex;

/// <summary>What to tell a Plex server after Maru's player saved where playback stands.</summary>
public enum PlexReportKind
{
    /// <summary>Played through (scrobble): Plex counts a view and clears the resume point.</summary>
    Watched,
    /// <summary>Marked not watched (unscrobble).</summary>
    Unwatched,
    /// <summary>A resume point (the timeline, state stopped); zero clears it.</summary>
    Resume,
}

public sealed record PlexReport(PlexReportKind Kind, TimeSpan At = default)
{
    public override string ToString() => Kind == PlexReportKind.Resume ? $"resume at {(int)At.TotalMinutes}:{At.Seconds:00}" : Kind.ToString().ToLowerInvariant();
}

/// <summary>
/// Where playback stands, both ways between Plex and Maru's PlayState: Plex keeps one view
/// count and one resume point per film or episode (in milliseconds); Maru's player decides them
/// with its own rules (PlaybackRules: credits, the last few minutes) and the server is told the
/// result, so the server's other players agree.
/// </summary>
public static class PlexPlayback
{
    /// <summary>A server item's play state as Maru's.</summary>
    public static PlayState State(PlexItem item, DateTime? fallbackPlayedUtc = null) => new(
        item.ViewOffsetMs is > 0 and var offset ? offset / 1000.0 : null,
        item.DurationMs is > 0 and var d ? d / 1000.0 : null,
        item.ViewCount,
        item.LastViewedAt is { } at ? DateTime.UnixEpoch.AddSeconds(at) : item.ViewOffsetMs is > 0 ? fallbackPlayedUtc : null);

    /// <summary>
    /// What the server must hear for a play state that changed from <paramref name="before"/>
    /// to <paramref name="after"/>, in order: a view (a new count) or no view, then the resume
    /// point when it moved (zero when it went away without a view). Nothing when nothing changed.
    /// </summary>
    public static IReadOnlyList<PlexReport> Reports(PlayState before, PlayState after)
    {
        var reports = new List<PlexReport>();
        bool viewed = after.PlayCount > before.PlayCount;
        bool unviewed = after.PlayCount == 0 && before.PlayCount > 0;
        if (viewed) reports.Add(new PlexReport(PlexReportKind.Watched));
        else if (unviewed) reports.Add(new PlexReport(PlexReportKind.Unwatched));
        if (after.ResumeSeconds is { } r)
        {
            // A view clears the server's resume point, so one kept after it (a rewatch stopped part-way) is sent again.
            if (r != before.ResumeSeconds || viewed || unviewed) reports.Add(new PlexReport(PlexReportKind.Resume, TimeSpan.FromSeconds(r)));
        }
        else if (before.ResumeSeconds is not null && !viewed && !unviewed)
        {
            reports.Add(new PlexReport(PlexReportKind.Resume, TimeSpan.Zero));
        }
        return reports;
    }

    /// <summary>"PG-13", "TV-MA", "ca/14A" as Maru's certification (the country before a slash, else the US).</summary>
    public static Couch.Core.Browse.AgeRating? Certification(string? contentRating)
    {
        if (string.IsNullOrWhiteSpace(contentRating)) return null;
        string v = contentRating.Trim();
        int slash = v.IndexOf('/');
        return slash > 0 && slash < v.Length - 1
            ? Couch.Core.Browse.AgeRatings.Certification(v[..slash], v[(slash + 1)..])
            : Couch.Core.Browse.AgeRatings.Certification("US", v);
    }

    /// <summary>The scheme of a picture's source on a Plex server, as the artwork loader is given it: plex-art://machine/width/path.</summary>
    public const string ArtScheme = "plex-art";

    /// <summary>A picture's source for the artwork loader (no address, no token): resolved by the server's client when it is drawn.</summary>
    public static string? ArtSource(string machineId, string? path, int width) =>
        string.IsNullOrEmpty(path) ? null : $"{ArtScheme}://{machineId}/{width}{(path.StartsWith('/') ? path : "/" + path)}";

    /// <summary>The server, width and path in a source made by <see cref="ArtSource"/>, or null for any other source.</summary>
    public static (string MachineId, int Width, string Path)? ParseArt(string source)
    {
        string prefix = ArtScheme + "://";
        if (!source.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var rest = source[prefix.Length..];
        int a = rest.IndexOf('/');
        if (a <= 0) return null;
        int b = rest.IndexOf('/', a + 1);
        if (b <= a + 1 || !int.TryParse(rest[(a + 1)..b], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int width)) return null;
        return (rest[..a], width, rest[b..]);
    }
}

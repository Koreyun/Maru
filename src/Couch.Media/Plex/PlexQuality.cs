namespace Couch.Media.Plex;

/// <summary>
/// How a Plex film plays: as the server's own file (<see cref="Original"/>), or converted by the
/// server to at most <see cref="Kbps"/> at <see cref="Width"/> x <see cref="Height"/> (its universal
/// transcoder), for a slow connection. The steps are the ones Plex's own apps offer.
/// </summary>
public sealed record PlexQuality(string Id, string Label, int Kbps, int Width, int Height)
{
    public bool IsOriginal => Kbps == 0;

    public static readonly PlexQuality Automatic = new("auto", "Automatic", 0, 0, 0);
    public static readonly PlexQuality Original = new("original", "Original", 0, 0, 0);

    /// <summary>What Automatic plays over Plex's relay, which Plex caps at about 2 Mbps.</summary>
    public static readonly PlexQuality RelayCap = new("720-2", "720p · 2 Mbps", 2000, 1280, 720);

    /// <summary>Every choice, as the player's Quality tab lists them.</summary>
    public static readonly IReadOnlyList<PlexQuality> All =
    [
        Automatic,
        Original,
        new("1080-20", "1080p · 20 Mbps", 20000, 1920, 1080),
        new("1080-12", "1080p · 12 Mbps", 12000, 1920, 1080),
        new("1080-8", "1080p · 8 Mbps", 8000, 1920, 1080),
        new("720-4", "720p · 4 Mbps", 4000, 1280, 720),
        RelayCap,
    ];

    public static PlexQuality ById(string? id) => All.FirstOrDefault(q => q.Id == id) ?? Automatic;

    /// <summary>
    /// What a choice plays as: Automatic is the original file, except over Plex's relay, where the
    /// original would stop to buffer all the time.
    /// </summary>
    public static PlexQuality Resolve(PlexQuality chosen, bool relay) =>
        chosen == Automatic ? (relay ? RelayCap : Original) : chosen;
}

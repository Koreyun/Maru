namespace Couch.Core.WebApps;

/// <summary>
/// A web app on Home's Apps row: a site opened full screen in
/// Microsoft Edge with its own profile folder, so its sign-in is kept and kept apart from every
/// other app and from the desk's own Edge. Built in (Netflix, YouTube...) or added by the person
/// in the desk's settings window. Kept in webapps.json (<see cref="WebAppList"/>).
/// </summary>
public sealed record WebApp
{
    /// <summary>Lowercase letters, digits and dashes (<see cref="WebAppRules.IsSafeId"/>): it names
    /// the app's profile folder.</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>The address it opens, always https (<see cref="WebAppRules.Validate"/>).</summary>
    public required string Url { get; init; }

    /// <summary>
    /// The site's own colour as "#RRGGBB", which tints its tile (Core AppTileLook keeps white
    /// text readable on it); empty: the accent-neutral tile. A colour, never a logo.
    /// </summary>
    public string Tint { get; init; } = "";

    /// <summary>
    /// A picture on this PC for the tile: the site's own icon, fetched when the app was added or
    /// when the person asked for it (never shipped), or a file the person chose. Null: the
    /// letter monogram.
    /// </summary>
    public string? IconFile { get; init; }

    /// <summary>The person chose the letter: the site's icon is then never fetched by itself.</summary>
    public bool UseLetter { get; init; }

    /// <summary>One of Maru's own (<see cref="WebAppCatalog"/>); the person can hide it but not
    /// remove it.</summary>
    public bool BuiltIn { get; init; }

    /// <summary>Shown on Home's Apps row.</summary>
    public bool OnHome { get; init; } = true;

    /// <summary>
    /// The site only shows its TV screens to a TV (YouTube's TV interface): with the workaround
    /// setting WebAppTvUserAgent on, Edge says it is one (<see cref="EdgeLaunch.TvUserAgent"/>).
    /// </summary>
    public bool WantsTvUserAgent { get; init; }

    /// <summary>
    /// The address of the service's own large icon (a built-in app only): fetched by itself the
    /// first time Home shows the app (setting WebAppIconsAuto), never shipped. Sites hand their
    /// pages' icons out at 16 to 64 px, too small for a TV tile; these are 150 to 512 px. Null: the
    /// site's page is read for its icon (Couch.Library SiteIcons).
    /// </summary>
    public string? IconUrl { get; init; }

    /// <summary>
    /// The site listens to the keyboard only, never to a controller (YouTube's TV interface): with
    /// setting WebAppControllerKeys on, the agent turns the pad into keys while it has the front
    /// (Core AppKeys). A built-in app only.
    /// </summary>
    public bool ControllerKeys { get; init; }

    /// <summary>The id the launch path (GamePlayController, the agent's log) knows it by:
    /// "webapp:netflix".</summary>
    public string GameId => WebAppIds.GameId(Id);
}

/// <summary>How a web app is named where games are: "webapp:" and its id.</summary>
public static class WebAppIds
{
    public const string Prefix = "webapp:";

    public static string GameId(string appId) => Prefix + appId;

    public static bool IsWebApp(string? gameId) => gameId is not null && gameId.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    public static string? AppId(string? gameId) => IsWebApp(gameId) ? gameId![Prefix.Length..] : null;
}

/// <summary>
/// The apps Maru offers by itself. Each is only a name, an address, the site's colour and where
/// the service keeps its own large icon: no logo is shipped. A tile shows the icon once fetched
/// from the service, else its first letter. YouTube opens its TV interface (youtube.com/tv), which it
/// only shows to TVs (see
/// <see cref="WebApp.WantsTvUserAgent"/>).
/// </summary>
public static class WebAppCatalog
{
    public static readonly IReadOnlyList<WebApp> BuiltIns =
    [
        new() { Id = "netflix", Name = "Netflix", Url = "https://www.netflix.com/browse", Tint = "#E50914", BuiltIn = true,
            IconUrl = "https://assets.nflxext.com/en_us/layout/ecweb/netflix-app-icon_152.jpg" },
        new() { Id = "youtube", Name = "YouTube", Url = "https://www.youtube.com/tv", Tint = "#FF0000", BuiltIn = true, WantsTvUserAgent = true, ControllerKeys = true,
            IconUrl = "https://www.gstatic.com/youtube/img/branding/favicon/favicon_192x192_v2.png" },
        new() { Id = "disneyplus", Name = "Disney+", Url = "https://www.disneyplus.com", Tint = "#113CCF", BuiltIn = true,
            IconUrl = "https://static-assets.bamgrid.com/product/disneyplus/favicons/msftpwa-512x512-aurora.b544236c6734eb78083b1f4f31d6f873.png" },
        new() { Id = "primevideo", Name = "Prime Video", Url = "https://www.primevideo.com", Tint = "#00A8E1", BuiltIn = true,
            IconUrl = "https://m.media-amazon.com/images/G/01/digital/video/DVUI/favicons/favicon-196x196.png" },
        new() { Id = "twitch", Name = "Twitch", Url = "https://www.twitch.tv", Tint = "#9146FF", BuiltIn = true,
            IconUrl = "https://www.twitch.tv/apple-touch-icon.png" },
        new() { Id = "plex", Name = "Plex", Url = "https://app.plex.tv/desktop", Tint = "#E5A00D", BuiltIn = true,
            IconUrl = "https://app.plex.tv/desktop/static/icon-ipad@2x.png" },
    ];

    public static WebApp? BuiltIn(string id) => BuiltIns.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
}

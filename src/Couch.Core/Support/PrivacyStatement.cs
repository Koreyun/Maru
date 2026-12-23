using Couch.Core.Secrets;
using Couch.Core.Settings;

namespace Couch.Core.Support;

/// <summary>One online service Maru may ask, and whether it is in use on this PC.</summary>
/// <param name="Name">The service as people know it.</param>
/// <param name="What">What it is asked for, in a few words.</param>
/// <param name="InUse">It can be asked with the settings and keys as they are now.</param>
/// <param name="Why">Why it is or is not in use (the key, or the setting).</param>
public sealed record OnlineService(string Name, string What, bool InUse, string Why)
{
    /// <summary>The line the About screen shows: "TMDB: in use. Film and show details and pictures; a
    /// key is set."</summary>
    public string Line => $"{Name}: {(InUse ? "in use" : "not in use")}. {What}; {Why}.";
}

/// <summary>
/// The plain offline and no-telemetry statement: one text, shown
/// in setup's Welcome step and in Settings, About, so the two can never say different things.
/// The services listed are every online lookup Maru makes; each is optional and only asked when
/// it is in use (Services). A test holds the statement to that list.
/// </summary>
public static class PrivacyStatement
{
    public const string Title = "Privacy";

    /// <summary>The short statement: what goes online, and what never does.</summary>
    public static readonly IReadOnlyList<string> Lines =
    [
        $"{Brand.AppName} works offline. It goes online only for the optional lookups you use: Steam store, SteamGridDB, IGDB, TMDB, IMDb and OpenSubtitles.",
        $"No account, no telemetry. Plex, if you sign in, hears what you watch, and Spotify what you play; nothing else about you is ever sent.",
    ];

    /// <summary>The names in the statement, in its order (the test checks each is a service below).</summary>
    public static readonly IReadOnlyList<string> ServiceNames = ["Steam store", "SteamGridDB", "IGDB", "TMDB", "IMDb", "OpenSubtitles"];

    /// <summary>Each lookup and whether it is in use, from the settings and which keys are set (never
    /// the keys themselves).</summary>
    public static IReadOnlyList<OnlineService> Services(CouchSettings s, Func<string, bool> hasKey)
    {
        bool grid = hasKey(ApiKeyNames.SteamGridDb);
        bool igdb = hasKey(ApiKeyNames.IgdbClientId) && hasKey(ApiKeyNames.IgdbClientSecret);
        return
        [
            new("Steam store", "Game genres, pictures, preview trailers, news and how rare achievements are, by the game's Steam number, no key",
                s.UseSteamStoreMetadata, s.UseSteamStoreMetadata ? "Steam store details is on" : "Steam store details is off"),
            new("SteamGridDB", "Covers, logos and backgrounds a game lacks",
                s.UseOnlineGameArtwork && grid, !grid ? "no key is set" : s.UseOnlineGameArtwork ? "a key is set" : "a key is set, but SteamGridDB and IGDB artwork is off"),
            new("IGDB", "Covers, synopses and age ratings a game lacks, through a Twitch sign-in",
                s.UseOnlineGameArtwork && igdb, !igdb ? "no key is set" : s.UseOnlineGameArtwork ? "a key is set" : "a key is set, but SteamGridDB and IGDB artwork is off"),
            new("TMDB", "Film and show details and pictures",
                hasKey(ApiKeyNames.Tmdb), hasKey(ApiKeyNames.Tmdb) ? "a key is set" : "no key is set"),
            new("IMDb", "Film and show scores, from the list it publishes, about once a day, no key",
                s.UseImdbRatings, s.UseImdbRatings ? "IMDb scores is on" : "IMDb scores is off"),
            new("OpenSubtitles", "Subtitles, when you search for them" + (s.AutoFetchSubtitles ? " or a film has none" : ""),
                hasKey(ApiKeyNames.OpenSubtitles), hasKey(ApiKeyNames.OpenSubtitles) ? "a key is set" : "no key is set"),
        ];
    }

    /// <summary>Besides the lookups: the services signed in to, the downloads Maru makes only when
    /// asked, and what listens on the home network, so the list is complete.</summary>
    public static IReadOnlyList<string> AlsoOnline(CouchSettings s) =>
    [
        string.IsNullOrWhiteSpace(s.UpdateSource)
            ? "Updates: not in use. No update source is set, so it never looks for updates."
            : "Updates: in use. It looks for a new version at the update source you set.",
        "Plex: only after you sign in. Your own server and plex.tv are asked for your library and told where you stopped.",
        "Spotify: only after you sign in. It is asked for your music and your searches there, and told what to play.",
        s.WebAppIconsAuto
            ? "App icons: the pictures of the apps on Home come from each service's own site."
            : "App icons: not fetched.",
        "The video player: downloaded from GitHub only when you choose Install video player.",
        "Google's Android tool: downloaded from Google only when you choose it in setup.",
        "The TV is controlled over your home network only; nothing about it goes online.",
        // Local network only, and only when turned on.
        s.PhoneRemote
            ? "Phone remote: on. Its page is on your home network only, and only phones you paired can press anything; nothing goes online."
            : s.OndolLink
                ? "Phone remote: off. Only the TV home screen link listens, on your home network, and only for your paired TV."
                : "Phone remote: off. Nothing listens on the network.",
        s.SessionStartAction.Trim().Length + s.SessionEndAction.Trim().Length > 0
            ? "Links and actions: as the TV starts or the desk comes back, what you chose is called or run. An address is told only which of the two it was."
            : "Links and actions: nothing is called or run.",
        "Logs stay on this PC; they leave it only if you send them yourself.",
    ];

    /// <summary>The About part: the statement, then each service and whether it is in use.</summary>
    public static (string Summary, IReadOnlyList<string> Paragraphs) AboutPart(CouchSettings s, Func<string, bool> hasKey)
    {
        var services = Services(s, hasKey);
        int used = services.Count(x => x.InUse);
        string summary = used == 0 ? "Nothing online in use" : $"{used} of {services.Count} lookups in use";
        return (summary, [.. Lines, .. services.Select(x => x.Line), .. AlsoOnline(s)]);
    }
}

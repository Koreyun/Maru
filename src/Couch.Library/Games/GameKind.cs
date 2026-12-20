namespace Couch.Library.Games;

/// <summary>
/// Is it a game? Steam installs apps through the same library as games (Wallpaper Engine,
/// Lossless Scaling, SteamVR tools), and a console's home should not offer them as something to
/// play. The store genres are the evidence that is saved with every game: Steam files software
/// under its software genres ("Utilities", "Animation &amp; Modeling", ...), and a real game
/// names at least one game genre. "Casual" and "Indie" do not count either way: Steam gives them
/// to apps too (Wallpaper Engine is Casual and Indie). Unknown genres (Epic, folder games, a
/// Steam app without appinfo) count as a game, so nothing is hidden on a guess.
/// </summary>
public static class GameKind
{
    /// <summary>Steam's software genres (store genre ids 51 to 60, but not Education).</summary>
    public static readonly IReadOnlySet<string> SoftwareGenres = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Utilities", "Animation & Modeling", "Design & Illustration", "Photo Editing", "Software Training",
        "Video Production", "Audio Production", "Web Publishing", "Game Development", AppMarker,
    };

    /// <summary>
    /// Saved among the genres of a Steam app whose own type (appinfo.vdf, common	ype) is not a
    /// game: an Application or a Tool (Wallpaper Engine, Lossless Scaling, SteamVR, Proton), a soundtrack or a film. It is
    /// never shown as a genre (it is in <see cref="SoftwareGenres"/>), and it makes the app software
    /// whatever its store genres say.
    /// </summary>
    public const string AppMarker = "Software";

    /// <summary>Steam's types that are not games (appinfo common	ype).</summary>
    public static readonly IReadOnlySet<string> AppTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Application", "Tool", "Config", "Music", "Video", "Series" };

    /// <summary>The genres to save for a Steam app of this type: with <see cref="AppMarker"/> added for an app or a tool.</summary>
    public static IReadOnlyList<string> WithType(string? steamType, IReadOnlyList<string> genres) =>
        steamType is not null && AppTypes.Contains(steamType) && !genres.Contains(AppMarker, StringComparer.OrdinalIgnoreCase) ? [.. genres, AppMarker] : genres;

    /// <summary>
    /// The setting ShowAppsInLibrary (read when the shell or the agent starts): apps are then
    /// listed like games, unless hidden by hand. Never set by tests; they call <see cref="HiddenAsApp"/>.
    /// </summary>
    public static bool ShowApps { get; set; }

    /// <summary>Hidden as an app: software the person has not chosen to show, while apps are not shown.</summary>
    public static bool HiddenAsApp(bool isSoftware, bool shownAnyway, bool showApps) => isSoftware && !shownAnyway && !showApps;

    /// <summary>Genres only a game has. Casual, Indie, Education and Free to Play are left out on purpose.</summary>
    public static readonly IReadOnlySet<string> GameGenres = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Action", "Adventure", "RPG", "Strategy", "Simulation", "Racing", "Sports", "Massively Multiplayer",
        "Shooter", "Puzzle", "Platformer", "Fighting", "Arcade", "Role-playing", "Horror",
    };

    /// <summary>True when the genres say software: Steam's own type said so (<see cref="AppMarker"/>), or at least one software genre and no game genre.</summary>
    public static bool IsSoftware(IReadOnlyCollection<string> genres) =>
        genres.Contains(AppMarker, StringComparer.OrdinalIgnoreCase)
        || (genres.Any(SoftwareGenres.Contains) && !genres.Any(GameGenres.Contains));
}

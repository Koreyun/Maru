namespace Couch.Library.Games;

/// <summary>Where a game came from. Stored by name in the database, so never rename.</summary>
public enum GameStore
{
    Manual,
    Steam,
    Epic,
    Gog,
    Xbox,

    /// <summary>Installed outside any store, found in one of the GameFolders.</summary>
    Folder,
}

/// <summary>Local image files (or remote URLs before they are cached) for one game.</summary>
public sealed record GameArtwork(
    string? Cover = null,
    string? Hero = null,
    string? Logo = null,
    string? Icon = null,
    string? Header = null)
{
    public static readonly GameArtwork None = new();

    /// <summary>Cover, hero and logo: what the grid and the details page need.</summary>
    public bool IsComplete => Cover is not null && Hero is not null && Logo is not null;

    public bool IsEmpty => Cover is null && Hero is null && Logo is null && Icon is null && Header is null;

    /// <summary>Keeps every image this set has and takes the missing ones from <paramref name="other"/>.</summary>
    public GameArtwork FillFrom(GameArtwork? other) => other is null ? this : new(
        Cover ?? other.Cover, Hero ?? other.Hero, Logo ?? other.Logo, Icon ?? other.Icon, Header ?? other.Header);
}

/// <summary>
/// What a store says a game is, beyond its name: a short synopsis, who made and published it,
/// when it came out, its age rating and screenshots (local files once cached, URLs before).
/// Filled by the Steam store's public details (SteamStoreMetadata) and, for Steam games, the
/// developer and release date from Steam's own appinfo.vdf; saved in library.db's game_info
/// side table. Every field may be missing: the screens leave out what is unknown.
/// </summary>
public sealed record GameInfo
{
    public static readonly GameInfo None = new();

    public string? Description { get; init; }
    public string? Developer { get; init; }
    public string? Publisher { get; init; }

    /// <summary>The release date when the store gives a whole one.</summary>
    public DateOnly? Released { get; init; }

    /// <summary>The release year (also when the store gives only a year).</summary>
    public int? ReleaseYear { get; init; }

    public Couch.Core.Browse.AgeRating? AgeRating { get; init; }

    public IReadOnlyList<string> Screenshots { get; init; } = [];

    /// <summary>
    /// The Steam store's categories ("Single-player", "Shared/Split Screen Co-op"), which the
    /// smart collection Couch co-op reads (GameSmartCollections). Null: the store was never asked
    /// (the enricher asks it once for a Steam game); empty: asked, none given.
    /// </summary>
    public IReadOnlyList<string>? Categories { get; init; }

    public bool IsEmpty => Description is null && Developer is null && Publisher is null && Released is null
        && ReleaseYear is null && AgeRating is null && Screenshots.Count == 0 && Categories is null;

    /// <summary>Keeps every field this has and takes the missing ones from <paramref name="other"/>.</summary>
    public GameInfo FillFrom(GameInfo? other) => other is null ? this : new()
    {
        Description = Description ?? other.Description,
        Developer = Developer ?? other.Developer,
        Publisher = Publisher ?? other.Publisher,
        Released = Released ?? other.Released,
        ReleaseYear = ReleaseYear ?? other.ReleaseYear ?? other.Released?.Year,
        AgeRating = AgeRating ?? other.AgeRating,
        Screenshots = Screenshots.Count > 0 ? Screenshots : other.Screenshots,
        Categories = Categories ?? other.Categories,
    };

    public bool Equals(GameInfo? other) =>
        other is not null && Description == other.Description && Developer == other.Developer && Publisher == other.Publisher
        && Released == other.Released && ReleaseYear == other.ReleaseYear && AgeRating == other.AgeRating
        && Screenshots.SequenceEqual(other.Screenshots)
        && (Categories is null ? other.Categories is null : other.Categories is not null && Categories.SequenceEqual(other.Categories));

    public override int GetHashCode() => HashCode.Combine(Description, Developer, ReleaseYear, AgeRating);
}

/// <summary>
/// How to start a game: either a URI handed to the Windows shell (steam://,
/// com.epicgames.launcher://, shell:AppsFolder\...) or an executable with arguments.
/// </summary>
public sealed record LaunchTarget(
    string? Uri = null,
    string? Executable = null,
    string Arguments = "",
    string? WorkingDirectory = null)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Uri) && string.IsNullOrWhiteSpace(Executable);

    public override string ToString() => Uri ?? (Executable + (Arguments.Length > 0 ? " " + Arguments : ""));
}

/// <summary>
/// One game in the library. What an importer reads (name, folders, launch, artwork) is
/// refreshed on every scan; what the person did (play time, last played, hidden, favourite,
/// when it was added) is kept by the library across scans.
/// </summary>
public sealed record Game
{
    /// <summary>Stable id: "steam:440", "epic:Fortnite", "gog:1456460669", "xbox:&lt;family name&gt;".</summary>
    public required string Id { get; init; }
    public required GameStore Store { get; init; }
    public required string StoreId { get; init; }
    public required string Name { get; init; }

    /// <summary>The game's own folder. Exit tracking watches processes started from inside it.</summary>
    public string? InstallDirectory { get; init; }

    /// <summary>The main executable, if the store says which one it is.</summary>
    public string? Executable { get; init; }

    public LaunchTarget Launch { get; init; } = new();
    public GameArtwork Artwork { get; init; } = GameArtwork.None;

    /// <summary>False once a scan no longer finds it; the play history is kept.</summary>
    public bool Installed { get; init; } = true;

    /// <summary>Found by an importer that is not yet proven reliable (see LibraryScan).</summary>
    public bool Experimental { get; init; }

    /// <summary>Play time Couch itself recorded: the sum of the sessions it launched and watched.</summary>
    public TimeSpan PlayTime { get; init; }

    /// <summary>
    /// Play time the store itself reports (Steam's localconfig.vdf, GOG Galaxy's database),
    /// zero when the store keeps none. Refreshed on every scan; never added to
    /// <see cref="PlayTime"/> (see <see cref="TotalPlayTime"/>).
    /// </summary>
    public TimeSpan StorePlayTime { get; init; }

    /// <summary>
    /// What the screens show: the larger of the store's figure and Couch's own. A store counts
    /// every minute the game ran, including the sessions Couch launched and recorded, so adding
    /// the two would count those sessions twice; the larger one never undercounts either.
    /// </summary>
    public TimeSpan TotalPlayTime => StorePlayTime > PlayTime ? StorePlayTime : PlayTime;

    /// <summary>The later of Couch's last session and the store's own last played.</summary>
    public DateTime? LastPlayedUtc { get; init; }

    /// <summary>
    /// Genres the store's local files name ("Action", "RPG"), in the store's order; empty when
    /// the store keeps none on this PC (Epic, folder games). Search offers them as filters.
    /// </summary>
    public IReadOnlyList<string> Genres { get; init; } = [];
    public DateTime AddedUtc { get; init; }
    /// <summary>The person chose Hide from the library.</summary>
    public bool Hidden { get; init; }

    /// <summary>
    /// The person chose Show in the library for something Maru hides by itself (an app such as
    /// Wallpaper Engine, see <see cref="GameKind"/>). Saved, so the choice outlives every scan.
    /// </summary>
    public bool ShownAnyway { get; init; }
    public bool Favourite { get; init; }

    /// <summary>The store's synopsis, developer, release date, age rating and screenshots (see <see cref="GameInfo"/>).</summary>
    public GameInfo Info { get; init; } = GameInfo.None;

    /// <summary>Software rather than a game, by its store genres (<see cref="GameKind.IsSoftware"/>).</summary>
    public bool IsSoftware => GameKind.IsSoftware(Genres);

    /// <summary>
    /// Left out of Home, Continue playing, search and the default grid ("Show hidden" shows it):
    /// hidden by the person, or software the person has not chosen to show.
    /// </summary>
    public bool IsHidden => Hidden || GameKind.HiddenAsApp(IsSoftware, ShownAnyway, GameKind.ShowApps);

    /// <summary>
    /// What the person changed by hand (Edit game: the name, artwork, program and arguments),
    /// already applied to the fields above; null when nothing was changed. Kept in library.db's
    /// game_overrides side table (<see cref="GameOverride"/>), so no scan or online look replaces it.
    /// </summary>
    public GameOverride? Edits { get; init; }

    public bool Equals(Game? other) =>
        other is not null && Id == other.Id && Store == other.Store && StoreId == other.StoreId && Name == other.Name
        && InstallDirectory == other.InstallDirectory && Executable == other.Executable && Launch == other.Launch
        && Artwork == other.Artwork && Installed == other.Installed && Experimental == other.Experimental
        && PlayTime == other.PlayTime && StorePlayTime == other.StorePlayTime && LastPlayedUtc == other.LastPlayedUtc
        && AddedUtc == other.AddedUtc && Hidden == other.Hidden && ShownAnyway == other.ShownAnyway && Favourite == other.Favourite
        && Genres.SequenceEqual(other.Genres) && Info == other.Info && Edits == other.Edits;

    public override int GetHashCode() => HashCode.Combine(Id, Name, Installed, PlayTime, StorePlayTime, LastPlayedUtc);

    public static string MakeId(GameStore store, string storeId) => store.ToString().ToLowerInvariant() + ":" + storeId;
}

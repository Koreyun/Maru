using System.Text.Json;
using Couch.Core.Browse;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Stats;
using Serilog;

namespace Couch.Core.Profiles;

/// <summary>One stretch of play under a profile: a game ("game") or watching ("watch"), with the title's key.</summary>
public sealed record ProfileSession(string Kind, string Key, DateTime StartUtc, DateTime EndUtc)
{
    public const string Game = "game", Watch = "watch";
}

/// <summary>
/// What is a profile's own: its favourite games, its Continue
/// removals and its stretches of play (which give its Continue row and its stats). The libraries
/// themselves are shared. Everyone has none: it sees the whole household's, as before profiles.
/// </summary>
public sealed record ProfileData
{
    public IReadOnlyList<string> Favourites { get; init; } = [];
    public IReadOnlyList<ProfileSession> Sessions { get; init; } = [];
    public IReadOnlyDictionary<string, DateTime> Dismissed { get; init; } = new Dictionary<string, DateTime>();

    /// <summary>The most stretches kept (the oldest go first): a year of evenings is far fewer.</summary>
    public const int MaxSessions = 5000;
}

/// <summary>
/// profiles\{id}.json beside profiles.json: each profile's own data (Everyone keeps none). Read
/// when a profile is chosen, written after each change; one that cannot be read starts empty
/// (logged) and is only replaced by the next change.
/// </summary>
public sealed class ProfileDataStore(IFileSystem files, string folder, ILogger log)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static string FolderIn(IAppPaths paths) => Path.Combine(paths.DataDirectory, "profiles");

    private string PathOf(string id) => Path.Combine(folder, id + ".json");

    public ProfileData Load(string id)
    {
        if (string.Equals(id, UserProfile.EveryoneId, StringComparison.OrdinalIgnoreCase)) return new ProfileData();
        _held = null;
        try
        {
            string p = PathOf(id);
            return files.FileExists(p) ? JsonSerializer.Deserialize<ProfileData>(files.ReadAllText(p)) ?? new ProfileData() : new ProfileData();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (ProfileStore.IsHeld(ex)) _held = id;
            log.Warn($"profiles: {id}'s own data cannot be read ({ex.Message}); {(_held is null ? "it starts empty" : "held by another program; nothing is written over it until it can be")}");
            return new ProfileData();
        }
    }

    // Whose file the last Load could not open: what Load gave is empty, not what is saved.
    private volatile string? _held;

    /// <summary>The last <see cref="Load"/> of this profile could not open its file (another program held it).</summary>
    public bool HeldAtLoad(string id) => string.Equals(_held, id, StringComparison.OrdinalIgnoreCase);

    public void Save(string id, ProfileData data)
    {
        if (string.Equals(id, UserProfile.EveryoneId, StringComparison.OrdinalIgnoreCase)) return;
        if (HeldAtLoad(id))
        {
            log.Warn($"profiles: {id}'s own data could not be read, so it is not written over; this change is not kept");
            return;
        }
        try
        {
            files.CreateDirectory(folder);
            files.WriteAllText(PathOf(id), JsonSerializer.Serialize(data, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"profiles: {id}'s own data could not be saved: {ex.Message}");
        }
    }
}

/// <summary>
/// The rules of the profile in use, pure: what a Kids profile may see, and what is a profile's
/// own (favourites, Continue, stats). Everyone sees and keeps everything as before profiles. Every
/// screen asks the same scope, so games, films, shows, Search, Continue and the smart rows agree.
/// </summary>
public sealed class ProfileScope
{
    public ProfileScope(UserProfile profile, ProfileData data, bool allowUnrated)
    {
        Profile = profile;
        Data = data;
        AllowUnrated = allowUnrated;
    }

    public static readonly ProfileScope Everyone = new(UserProfile.Everyone, new ProfileData(), allowUnrated: true);

    public UserProfile Profile { get; }
    public ProfileData Data { get; }

    /// <summary>KidsAllowUnrated: a Kids profile also sees titles with no rating.</summary>
    public bool AllowUnrated { get; }

    public bool IsEveryone => Profile.IsEveryone;
    public bool Kids => Profile.Kids;

    /// <summary>A Kids profile has no Settings, no web apps, no Music (one person's own Spotify, with no age limits) and no Shut down.</summary>
    public bool SettingsHidden => Kids;
    public bool WebAppsHidden => Kids;
    public bool MusicHidden => Kids;
    public bool ShutDownHidden => Kids;

    public bool AllowsGame(AgeRating? rating) => !Kids || RatingRules.AllowsGame(rating, Profile.Limits, AllowUnrated);

    public bool AllowsWatch(AgeRating? certification) => !Kids || RatingRules.AllowsWatch(certification, Profile.Limits, AllowUnrated);

    /// <summary>A game is a favourite: the library's mark for Everyone, the profile's own list otherwise.</summary>
    public bool IsFavourite(string gameId, bool libraryFavourite) =>
        IsEveryone ? libraryFavourite : Data.Favourites.Contains(gameId, StringComparer.OrdinalIgnoreCase);

    /// <summary>When this profile last played a title (its key, "game:steam:440"), or null; for Everyone, the library's own time.</summary>
    public DateTime? LastPlayed(string key, DateTime? library) =>
        IsEveryone ? library : Data.Sessions.Where(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)).Select(s => (DateTime?)s.EndUtc).Max();

    /// <summary>
    /// A Continue candidate as this profile sees it: Everyone's as it is; another profile's only
    /// when it played it, at the time it did. Null: not in this profile's row.
    /// </summary>
    public ContinueCandidate? Continue(ContinueCandidate c)
    {
        if (IsEveryone) return c;
        return LastPlayed(c.Key, null) is { } at ? c with { ActivityUtc = at } : null;
    }

    /// <summary>
    /// The stats' sessions this profile played: Everyone's are all of them; another profile's are
    /// those that started inside one of its own stretches of play of the same kind (a game, or
    /// watching), a minute either side, so the libraries' own records keep the times and names.
    /// </summary>
    public IReadOnlyList<PlayRecord> Records(IEnumerable<PlayRecord> all)
    {
        if (IsEveryone) return [.. all];
        var slack = TimeSpan.FromMinutes(1);
        return [.. all.Where(r =>
        {
            string kind = r.Kind == PlayKind.Game ? ProfileSession.Game : ProfileSession.Watch;
            return Data.Sessions.Any(s => s.Kind == kind && r.StartUtc >= s.StartUtc - slack && r.StartUtc <= s.EndUtc + slack);
        })];
    }

    // ---- changes: each gives the data to save ----

    public static ProfileData WithFavourite(ProfileData data, string gameId, bool favourite)
    {
        var set = data.Favourites.Where(f => !string.Equals(f, gameId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (favourite) set.Add(gameId);
        return data with { Favourites = set };
    }

    public static ProfileData WithSession(ProfileData data, ProfileSession session)
    {
        var list = data.Sessions.Append(session).OrderBy(s => s.StartUtc).ToList();
        if (list.Count > ProfileData.MaxSessions) list = list.Skip(list.Count - ProfileData.MaxSessions).ToList();
        return data with { Sessions = list };
    }

    public static ProfileData WithDismissed(ProfileData data, string key, DateTime atUtc) =>
        data with { Dismissed = new Dictionary<string, DateTime>(data.Dismissed, StringComparer.OrdinalIgnoreCase) { [key] = atUtc } };

    public static ProfileData WithoutDismissed(ProfileData data, IEnumerable<string> keys)
    {
        var d = new Dictionary<string, DateTime>(data.Dismissed, StringComparer.OrdinalIgnoreCase);
        foreach (var k in keys) d.Remove(k);
        return data with { Dismissed = d };
    }
}

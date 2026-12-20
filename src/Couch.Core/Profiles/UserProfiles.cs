using System.Text.Json;
using System.Text.Json.Serialization;
using Couch.Core.IO;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Profiles;

/// <summary>
/// One person on the couch: a name and a picture, no account.
/// "Everyone" is always there and comes first. A Kids profile sees only what its limits allow,
/// and leaving it asks for the PIN.
/// </summary>
public sealed record UserProfile
{
    public const string EveryoneId = "everyone";

    public string Id { get; init; } = EveryoneId;
    public string Name { get; init; } = "Everyone";

    /// <summary>Its picture: one of the design system's avatars (Couch.Core.Design.ProfileLook.Avatars).</summary>
    public string Picture { get; init; } = "wood";

    public bool Kids { get; init; }

    /// <summary>A Kids profile's limits (ignored for everyone else).</summary>
    public RatingLimits Limits { get; init; } = RatingLimits.Default;

    [JsonIgnore]
    public bool IsEveryone => string.Equals(Id, EveryoneId, StringComparison.OrdinalIgnoreCase);

    public static readonly UserProfile Everyone = new();
}

/// <summary>The profiles and the PIN, as profiles.json keeps them (the PIN sealed with DPAPI, never in plain text).</summary>
public sealed record ProfileList
{
    public IReadOnlyList<UserProfile> Profiles { get; init; } = [UserProfile.Everyone];

    /// <summary>The PIN's salted hash, sealed for this Windows user (PinLock.Seal); empty: no PIN set.</summary>
    public string Pin { get; init; } = "";

    /// <summary>The profile that was in use last (couch mode starts there when it does not ask).</summary>
    public string Last { get; init; } = UserProfile.EveryoneId;

    [JsonIgnore]
    public bool HasPin => Pin.Length > 0;

    /// <summary>"Who's watching?" is worth asking: there is someone besides Everyone.</summary>
    [JsonIgnore]
    public bool AskWho => Profiles.Count > 1;

    public UserProfile Find(string? id) =>
        Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Profiles[0];

    /// <summary>Everyone first, always present, ids unique; names trimmed, never empty.</summary>
    public ProfileList Normalized()
    {
        var list = new List<UserProfile> { Profiles.FirstOrDefault(p => p.IsEveryone) is { } e ? e with { Kids = false } : UserProfile.Everyone };
        foreach (var p in Profiles.Where(p => !p.IsEveryone && p.Id.Trim().Length > 0))
        {
            if (list.Any(x => string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(p with { Name = p.Name.Trim().Length == 0 ? "Profile" : p.Name.Trim() });
        }
        return this with { Profiles = list };
    }

    /// <summary>A new id for a profile named so ("Mia" -> "mia", "mia-2" when taken).</summary>
    /// <param name="taken">Ids still taken though no profile has them (a removed profile's data file).</param>
    public string NewId(string name, Func<string, bool>? taken = null)
    {
        string stem = new string(name.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (stem.Length == 0 || stem == UserProfile.EveryoneId) stem = "profile";
        string id = stem;
        for (int n = 2; Profiles.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) || taken?.Invoke(id) == true; n++) id = $"{stem}-{n}";
        return id;
    }
}

/// <summary>
/// profiles.json in Maru's data folder: the profiles and the sealed PIN. Read again on every
/// load (the desk window and the shell both change it); a file that cannot be read gives
/// Everyone alone, logged, and is never overwritten until something is saved.
/// </summary>
public sealed class ProfileStore(IFileSystem files, string path, ILogger log)
{
    public const string FileName = "profiles.json";

    public static string PathIn(IAppPaths paths) => Path.Combine(paths.DataDirectory, FileName);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string FilePath => path;

    /// <summary>
    /// A profile's own data (favourites, hours, Continue removals) is still kept under this id: a
    /// new profile must not take it over, or it would get a removed person's data.
    /// </summary>
    public bool DataKept(string id)
    {
        try { return files.FileExists(Path.Combine(Path.GetDirectoryName(path) ?? "", "profiles", id + ".json")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    public ProfileList Load()
    {
        _heldAtLoad = false;
        try
        {
            if (!files.FileExists(path)) return new ProfileList();
            return (JsonSerializer.Deserialize<ProfileList>(files.ReadAllText(path)) ?? new ProfileList()).Normalized();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _heldAtLoad = IsHeld(ex);
            log.Warn($"profiles: {FileName} cannot be read ({ex.Message}); Everyone only");
            return new ProfileList();
        }
    }

    // The last Load could not open the file: a list built from it is "Everyone only".
    private volatile bool _heldAtLoad;

    /// <summary>The last <see cref="Load"/> could not open the file (another program held it): its list is a stand-in, not what is saved.</summary>
    public bool LastLoadHeld => _heldAtLoad;

    public void Save(ProfileList list)
    {
        var normal = list.Normalized();
        // A list read while the file was held, saved once it is free again, wrote every profile and
        // the PIN away all the same: refused until a load succeeds.
        if (_heldAtLoad) throw new IOException($"{FileName} could not be read when the list was; nothing saved, so nothing in it is lost");
        StillReadable(files, path, FileName);
        files.CreateDirectory(Path.GetDirectoryName(path)!);
        files.WriteAllText(path, JsonSerializer.Serialize(normal, Json));
        log.Line($"profiles: saved {normal.Profiles.Count} ({string.Join(", ", normal.Profiles.Select(p => p.Name + (p.Kids ? $" (kids: {p.Limits})" : "")))}); PIN {(normal.HasPin ? "set" : "not set")}");
    }

    /// <summary>
    /// A file another program holds is read as "Everyone only", and saving the list built from
    /// that wrote every profile and the PIN away. While the file is still
    /// held, the save is refused (IOException; the callers say it was not saved).
    /// </summary>
    internal static void StillReadable(IFileSystem files, string path, string name)
    {
        if (!files.FileExists(path)) return;
        try { files.ReadAllText(path); }
        catch (Exception ex) when (IsHeld(ex))
        {
            throw new IOException($"{name} could not be read just now; nothing saved, so nothing in it is lost", ex);
        }
    }

    /// <summary>The file is there but could not be opened (held, access refused), as against damaged or gone.</summary>
    internal static bool IsHeld(Exception ex) =>
        ex is (IOException and not FileNotFoundException and not DirectoryNotFoundException) or UnauthorizedAccessException;
}

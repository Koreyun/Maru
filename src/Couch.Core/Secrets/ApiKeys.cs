using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Couch.Core.Secrets;

/// <summary>The online services Couch can use a key for, by their configuration names.</summary>
public static class ApiKeyNames
{
    public const string SteamGridDb = "SteamGridDB:ApiKey";
    public const string IgdbClientId = "IGDB:ClientId";
    public const string IgdbClientSecret = "IGDB:ClientSecret";
    public const string Tmdb = "Tmdb:ApiKey";

    /// <summary>OpenSubtitles' consumer key (subtitles, P6): enough on its own for searching and a few downloads a day.</summary>
    public const string OpenSubtitles = "OpenSubtitles:ApiKey";

    /// <summary>
    /// An optional OpenSubtitles account for its higher daily download limit. Set only by the
    /// person (dotnet user-secrets, or the key store); never shown, never logged, redacted from
    /// send-logs bundles like the keys.
    /// </summary>
    public const string OpenSubtitlesUsername = "OpenSubtitles:Username";
    public const string OpenSubtitlesPassword = "OpenSubtitles:Password";

    /// <summary>
    /// The Steam Web API key: with it, Maru lists the Steam games you
    /// own that are not installed (IPlayerService/GetOwnedGames). Optional; the person's own.
    /// </summary>
    public const string SteamWebApi = "Steam:ApiKey";

    /// <summary>Whose games: a 64-bit Steam ID. Optional: else the account Steam marks as signed in last (loginusers.vdf).</summary>
    public const string SteamId = "Steam:Id";

    /// <summary>
    /// The Plex account's token, from signing in with a code at plex.tv/link (Pages/Plex): never
    /// typed, shown or logged, and redacted from send-logs bundles like the keys. No password.
    /// </summary>
    public const string PlexToken = "Plex:Token";

    /// <summary>This PC's own id to Plex (X-Plex-Client-Identifier), made once, so plex.tv lists Maru once.</summary>
    public const string PlexClientId = "Plex:ClientId";

    /// <summary>
    /// The client ID of a Spotify developer app (no secret: the sign-in is PKCE). The person's own,
    /// entered on Music's sign-in page; a private build may carry one (SpotifyClientId.BuiltIn).
    /// </summary>
    public const string SpotifyClientId = "Spotify:ClientId";

    /// <summary>The Spotify sign-in (Pages/Music), renewed by Spotify now and then: never typed, shown or logged.</summary>
    public const string SpotifyRefreshToken = "Spotify:RefreshToken";

    public static readonly IReadOnlyList<string> All =
        [SteamGridDb, IgdbClientId, IgdbClientSecret, Tmdb, OpenSubtitles, OpenSubtitlesUsername, OpenSubtitlesPassword, SteamWebApi, SteamId, PlexToken, PlexClientId, SpotifyClientId, SpotifyRefreshToken];

    /// <summary>
    /// The person's own OpenSubtitles account, and the Plex and Spotify sign-ins (made by signing in):
    /// read by the app, never entered or shown on the key page.
    /// </summary>
    public static readonly IReadOnlyList<string> OwnerOnly = [OpenSubtitlesUsername, OpenSubtitlesPassword, PlexToken, PlexClientId, SpotifyRefreshToken];

    /// <summary>
    /// Keys entered at the desk (the settings window's Steam section), not on the TV: a 32-letter
    /// key is typed with a keyboard, and the TV's key page has room for its five rows only.
    /// Spotify's client ID is entered on Music's own sign-in page, which is done at the desk too.
    /// </summary>
    public static readonly IReadOnlyList<string> DeskOnly = [SteamWebApi, SteamId, SpotifyClientId];

    /// <summary>
    /// The keys a person enters on "Online artwork and details": every key the app reads but the
    /// person's account and the desk's own. The page has a row for each (a test holds it to that).
    /// </summary>
    public static readonly IReadOnlyList<string> Entered = All.Except(OwnerOnly).Except(DeskOnly).ToList();
}

/// <summary>
/// The person's own API keys (SteamGridDB, IGDB, TMDB, OpenSubtitles). Values are never logged, never
/// written to settings.json and never put in a send-logs bundle.
/// </summary>
public interface IApiKeys
{
    /// <summary>The saved value, or null.</summary>
    string? Get(string name);

    /// <summary>Saves a value; null or blank removes it.</summary>
    void Set(string name, string? value);
}

/// <summary>Encrypts and decrypts the key file for the current Windows user (DPAPI in Platform.Windows; a fake in tests).</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] protectedBytes);
}

/// <summary>
/// Keys in one file, normally %LOCALAPPDATA%\Maru\keys.dat: a small JSON object, encrypted
/// as a whole by <see cref="ISecretProtector"/> so only this Windows user on this PC can read
/// it. A file that cannot be decrypted (copied from another user or PC) reads as empty and is
/// only replaced when a key is saved.
/// </summary>
public sealed class ApiKeyStore(string path, ISecretProtector protector) : IApiKeys
{
    public const string FileName = "keys.dat";

    private readonly object _gate = new();

    public string FilePath { get; } = path;

    /// <summary>Why the file could not be read the last time (never the content), or null.</summary>
    public string? LastProblem { get; private set; }

    public string? Get(string name)
    {
        lock (_gate) return Load().TryGetValue(name, out var v) && v.Length > 0 ? v : null;
    }

    public void Set(string name, string? value)
    {
        lock (_gate)
        {
            var all = Load();
            // A file someone else held for a moment (a virus scan, a backup) read as empty, and
            // saving that wrote every other key away. Refuse instead: the
            // callers say it could not be saved, and the keys stay.
            if (_heldAtLoad) throw new IOException($"{FileName} could not be read just now; nothing saved, so no key is lost");
            // A file that cannot be decrypted or parsed (another Windows user's, damaged) is kept
            // beside the new one rather than lost.
            if (LastProblem is not null) KeepUnreadable();
            if (string.IsNullOrWhiteSpace(value)) all.Remove(name);
            else all[name] = value.Trim();
            if (Path.GetDirectoryName(FilePath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(all);
            byte[] sealedBytes = protector.Protect(plain);
            Array.Clear(plain);
            string temp = FilePath + ".new";
            File.WriteAllBytes(temp, sealedBytes);
            File.Move(temp, FilePath, overwrite: true);
        }
    }

    private bool _heldAtLoad;

    private void KeepUnreadable()
    {
        try { File.Copy(FilePath, FilePath + ".unreadable", overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private Dictionary<string, string> Load()
    {
        LastProblem = null;
        _heldAtLoad = false;
        if (!File.Exists(FilePath)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            byte[] plain = protector.Unprotect(File.ReadAllBytes(FilePath));
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? [];
            Array.Clear(plain);
            return new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or System.Security.Cryptography.CryptographicException)
        {
            LastProblem = $"{FileName} could not be read ({ex.GetType().Name}); treated as empty";
            _heldAtLoad = ex is IOException or UnauthorizedAccessException;
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }
}

/// <summary>No key store (tests, other platforms).</summary>
public sealed class NoApiKeys : IApiKeys
{
    public static readonly NoApiKeys Instance = new();
    public string? Get(string name) => null;
    public void Set(string name, string? value) { }
}

/// <summary>Where each key comes from and how it is shown.</summary>
public static class ApiKeySources
{
    /// <summary>
    /// One configuration for the artwork providers and the TMDB client: the key store first,
    /// then <paramref name="fallback"/> (dotnet user-secrets on a developer's PC), then none.
    /// </summary>
    public static IConfiguration Build(IApiKeys store, IConfiguration? fallback = null)
    {
        var builder = new ConfigurationBuilder();
        // Later sources win in Microsoft.Extensions.Configuration, so the store goes last.
        if (fallback is not null) builder.AddConfiguration(fallback);
        var stored = ApiKeyNames.All.Select(n => (n, store.Get(n))).Where(x => x.Item2 is not null)
            .ToDictionary(x => x.n, x => x.Item2);
        builder.AddInMemoryCollection(stored);
        return builder.Build();
    }

    /// <summary>Where a key's value comes from, for the settings screen.</summary>
    public static string Origin(string name, IApiKeys store, IConfiguration? fallback) =>
        store.Get(name) is not null ? "saved on this PC"
        : !string.IsNullOrWhiteSpace(fallback?[name]) ? "from user-secrets"
        : "not set";

    /// <summary>
    /// A key as the screen shows it: dots and its last four characters ("••••••••3f9a"), or
    /// only dots when it is short; "Not set" for none. The full value is never shown.
    /// </summary>
    public static string Mask(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Not set";
        value = value.Trim();
        const int dots = 8;
        return value.Length <= 8 ? new string('•', dots) : new string('•', dots) + value[^4..];
    }
}

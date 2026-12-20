using Couch.Library.Games;

namespace Couch.Library.Import;

public sealed record SteamImportOptions
{
    /// <summary>Use this Steam folder instead of the one in the registry ('' = registry).</summary>
    public string SteamPath { get; init; } = "";

    /// <summary>
    /// Steam installs these as "apps" but they are not games: shared redistributables,
    /// runtimes, Proton and SteamVR. Kept as a setting so a wrong entry can be taken out.
    /// </summary>
    public IReadOnlyCollection<string> IgnoredAppIds { get; init; } =
    [
        "228980",                                       // Steamworks Common Redistributables
        "1070560", "1391110", "1628350", "1826330",     // Steam Linux Runtime versions
        "961940", "1054830", "1113280", "1245040", "1420170", "1493710", "1580130",
        "1887720", "2180100", "2230260", "2348590", "2805730", "3658110", // Proton versions
        "250820",                                       // SteamVR
    ];

    /// <summary>
    /// Whose play time to read: a 64-bit Steam id or the account id of a userdata folder
    /// ('' = the account loginusers.vdf marks most recent).
    /// </summary>
    public string SteamUserId { get; init; } = "";

    /// <summary>Read each game's play time and last played from the account's localconfig.vdf.</summary>
    public bool ReadPlayTime { get; init; } = true;

    /// <summary>Read each game's genres from Steam's app cache (appcache\appinfo.vdf).</summary>
    public bool ReadGenres { get; init; } = true;
}

/// <summary>
/// Installed Steam games, read from Steam's own files: the Steam folder from the registry
/// (HKCU\Software\Valve\Steam, SteamPath), every library listed in
/// steamapps\libraryfolders.vdf, and each library's appmanifest_*.acf. Play time and last
/// played come from the signed-in account's localconfig.vdf (<see cref="SteamLocalConfig"/>),
/// genres from the app cache (<see cref="SteamAppInfo"/>). Read only.
/// </summary>
public sealed class SteamImporter : IGameImporter
{
    public const string RegistryKey = @"Software\Valve\Steam";

    // AppState.StateFlags bit: the app is fully installed (it stays set during an update).
    private const long FullyInstalled = 4;

    // The last second DateTimeOffset can hold (9999-12-31).
    internal const long MaxUnixSeconds = 253_402_300_799;

    private readonly ILibraryFiles _files;
    private readonly IRegistryReader _registry;
    private readonly SteamImportOptions _options;
    private readonly HashSet<string> _ignored;

    public SteamImporter(ILibraryFiles files, IRegistryReader registry, SteamImportOptions? options = null)
    {
        _files = files;
        _registry = registry;
        _options = options ?? new SteamImportOptions();
        _ignored = new(_options.IgnoredAppIds, StringComparer.Ordinal);
    }

    public GameStore Store => GameStore.Steam;
    public bool Experimental => false;

    public static string LaunchUri(string appId) => "steam://rungameid/" + appId;

    /// <summary>The Steam folder, or null if Steam is not installed.</summary>
    public string? FindSteam()
    {
        string? path = _options.SteamPath.Length > 0
            ? _options.SteamPath
            : _registry.GetValue(RegistryHive.CurrentUser, RegistryKey, "SteamPath");
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = PathText.Normalize(path);
        return _files.DirectoryExists(path) ? path : null;
    }

    public ImportResult Import()
    {
        string? steam = FindSteam();
        if (steam is null) return ImportResult.NotInstalled(Store, "steam: not installed (no SteamPath in the registry, or the folder is missing)");

        var notes = new List<string> { "steam: found at " + steam };
        var problems = new List<string>();
        var libraries = ReadLibraries(steam, notes, problems, out bool whole);
        var unread = new List<string>();
        var unlisted = new List<string>();

        var games = new Dictionary<string, Game>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            string steamapps = PathText.Join(library.Path, "steamapps");
            var manifests = _files.Files(steamapps, "appmanifest_*.acf");
            if (manifests.Count == 0 && _files.DirectoryExists(steamapps) && !_files.CanList(steamapps))
            {
                unlisted.Add(library.Path);
                problems.Add($"steam: {steamapps} could not be looked at; its games are kept as they were");
            }
            notes.Add($"steam: library {library.Path}: {manifests.Count} app manifests");
            foreach (var file in manifests)
            {
                var game = ReadManifest(file, steamapps, problems, unread);
                if (game is null) continue;
                if (games.TryGetValue(game.StoreId, out var existing))
                {
                    // The same app in two libraries (a copy left behind after a move): the
                    // library Steam lists it under wins, else the first one found.
                    bool listedHere = library.Apps.Contains(game.StoreId);
                    problems.Add($"steam: app {game.StoreId} ({game.Name}) has manifests in two libraries; using {(listedHere ? game.InstallDirectory : existing.InstallDirectory)}");
                    if (listedHere) games[game.StoreId] = game;
                    continue;
                }
                games[game.StoreId] = game;
            }
        }
        if (_options.ReadPlayTime) AddPlayTime(steam, games, notes, problems);
        if (_options.ReadGenres) AddGenres(steam, games, notes, problems);
        return new(Store, true, [.. games.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)], notes, problems)
        {
            // Steam writes these files while it runs: one that could not be read is not a game uninstalled.
            UnreachableRoots = unlisted, UnreadIds = unread, Incomplete = !whole,
        };
    }

    /// <summary>The account whose userdata folder holds the play time, or null (with a note saying why).</summary>
    public string? FindAccountId(string steam, List<string> notes)
    {
        string wanted = _options.SteamUserId.Trim();
        if (wanted.Length > 0)
        {
            return long.TryParse(wanted, out long n) && n > SteamLocalConfig.SteamId64Base
                ? (n - SteamLocalConfig.SteamId64Base).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : wanted;
        }
        string file = PathText.Join(steam, @"config\loginusers.vdf");
        if (_files.FileExists(file))
        {
            try
            {
                var user = SteamLocalConfig.PickUser(SteamLocalConfig.ParseLoginUsers(_files.ReadAllText(file)));
                if (user is not null)
                {
                    notes.Add($"steam: play time from account {user.AccountId} ({(user.MostRecent ? "marked most recent" : "signed in last")})");
                    return user.AccountId;
                }
            }
            catch (Exception ex) { notes.Add($"steam: could not read {file}: {ex.Message}"); }
        }
        // No usable loginusers.vdf: only when exactly one account has a userdata folder ("0" is not an account).
        var accounts = _files.Directories(PathText.Join(steam, "userdata")).Select(Path.GetFileName)
            .Where(n => n is { Length: > 0 } && n != "0" && n.All(char.IsAsciiDigit)).ToList();
        if (accounts.Count == 1) return accounts[0];
        notes.Add($"steam: no play time: cannot tell which of {accounts.Count} accounts is yours (set SteamUserId)");
        return null;
    }

    private void AddPlayTime(string steam, Dictionary<string, Game> games, List<string> notes, List<string> problems)
    {
        if (games.Count == 0 || FindAccountId(steam, notes) is not { } account) return;
        string file = PathText.Join(steam, $@"userdata\{account}\config\localconfig.vdf");
        if (!_files.FileExists(file)) { notes.Add("steam: no play time: " + file + " is missing"); return; }
        IReadOnlyDictionary<string, SteamPlayRecord> records;
        try { records = SteamLocalConfig.ParseApps(_files.ReadAllText(file), out string? error); if (error is not null) problems.Add($"steam: {file} is partly unreadable: {error}"); }
        catch (Exception ex) { problems.Add($"steam: could not read {file}: {ex.Message}"); return; }
        int found = 0;
        foreach (var id in games.Keys.ToList())
        {
            if (!records.TryGetValue(id, out var r)) continue;
            var g = games[id];
            games[id] = g with
            {
                StorePlayTime = r.PlayTime,
                LastPlayedUtc = g.LastPlayedUtc is { } a && (r.LastPlayedUtc is null || a > r.LastPlayedUtc) ? a : r.LastPlayedUtc,
            };
            found++;
        }
        notes.Add($"steam: play time for {found} of {games.Count} games from localconfig.vdf");
    }

    private void AddGenres(string steam, Dictionary<string, Game> games, List<string> notes, List<string> problems)
    {
        if (games.Count == 0) return;
        string file = PathText.Join(steam, @"appcache\appinfo.vdf");
        if (!_files.FileExists(file)) { notes.Add("steam: no genres: " + file + " is missing"); return; }
        byte[] data;
        try { data = _files.ReadAllBytes(file); }
        catch (Exception ex) { problems.Add($"steam: could not read {file}: {ex.Message}"); return; }
        var details = SteamAppInfo.Read(data, games.Keys.ToHashSet(StringComparer.Ordinal), out string? problem);
        if (problem is not null) problems.Add("steam: " + problem);
        int found = 0;
        foreach (var (id, d) in details)
        {
            if (!games.TryGetValue(id, out var g)) continue;
            // The developer and release date come along: offline, so a details page has them before any online lookup.
            if (!d.Info.IsEmpty) games[id] = g = g with { Info = g.Info.FillFrom(d.Info) };
            // An Application or a Tool by Steam's own type is software whatever its genres say.
            var genres = GameKind.WithType(d.Type, d.Genres);
            if (genres.Count == 0) continue;
            games[id] = g with { Genres = genres };
            found++;
        }
        notes.Add($"steam: genres for {found} of {games.Count} games from appinfo.vdf");
    }

    /// <summary>Every library folder Steam lists that is there (Steam's own folder first): the same reading as the import.</summary>
    public IReadOnlyList<string> Libraries(string steam) => [.. ReadLibraries(steam, [], [], out _).Select(l => l.Path)];

    internal sealed record Library(string Path, HashSet<string> Apps);

    /// <param name="whole">False when the list is there but could not be read, or only in part.</param>
    private List<Library> ReadLibraries(string steam, List<string> notes, List<string> problems, out bool whole)
    {
        whole = true;
        var result = new List<Library>();
        void Add(string path, IEnumerable<string> apps)
        {
            path = PathText.Normalize(path);
            var found = result.FirstOrDefault(l => string.Equals(l.Path, path, StringComparison.OrdinalIgnoreCase));
            if (found is not null) { found.Apps.UnionWith(apps); return; }
            if (!_files.DirectoryExists(path)) { problems.Add("steam: library folder is missing: " + path); return; }
            result.Add(new Library(path, new HashSet<string>(apps, StringComparer.Ordinal)));
        }

        Add(steam, []);
        // Current Steam keeps the list in steamapps; older versions kept it in config.
        string? file = new[] { PathText.Join(steam, @"steamapps\libraryfolders.vdf"), PathText.Join(steam, @"config\libraryfolders.vdf") }
            .FirstOrDefault(_files.FileExists);
        if (file is null)
        {
            notes.Add("steam: no libraryfolders.vdf; only the Steam folder itself is scanned");
            return result;
        }
        string text;
        try { text = _files.ReadAllText(file); }
        catch (Exception ex) { problems.Add($"steam: could not read {file}: {ex.Message}"); whole = false; return result; }
        var folders = ParseLibraryFolders(text, out string? error);
        foreach (var (path, apps) in folders) Add(path, apps);
        if (error is not null) { whole = false; problems.Add($"steam: {file} is partly unreadable: {error}"); }
        else if (string.IsNullOrWhiteSpace(text)) { whole = false; problems.Add($"steam: {file} is empty"); }
        return result;
    }

    /// <summary>
    /// Library folders and the app ids Steam lists under each. Handles the current format
    /// ("0" { "path" "..." "apps" { ... } }) and the old one ("1" "D:\\SteamLibrary").
    /// </summary>
    public static IReadOnlyList<(string Path, IReadOnlyList<string> Apps)> ParseLibraryFolders(string text, out string? error)
    {
        var doc = KeyValues.Parse(text);
        error = doc.Error;
        var top = doc.Root.Children.FirstOrDefault(c => string.Equals(c.Name, "libraryfolders", StringComparison.OrdinalIgnoreCase));
        var list = new List<(string, IReadOnlyList<string>)>();
        if (top is null) return list;
        foreach (var entry in top.Children)
        {
            if (!entry.Name.All(char.IsDigit)) continue; // e.g. "contentstatsid", "TimeNextStatsReport"
            if (entry.Value is { Length: > 0 } oldPath) { list.Add((oldPath, [])); continue; }
            if (entry.Get("path") is not { Length: > 0 } path) continue;
            var apps = entry["apps"]?.Children.Select(a => a.Name).ToList() ?? [];
            list.Add((path, apps));
        }
        return list;
    }

    private Game? ReadManifest(string file, string steamapps, List<string> problems, List<string> unread)
    {
        string fileId = Path.GetFileNameWithoutExtension(file)["appmanifest_".Length..];
        string text;
        try { text = _files.ReadAllText(file); }
        catch (Exception ex) { problems.Add($"steam: could not read {file}: {ex.Message}"); unread.Add(fileId); return null; }
        Game? game;
        string? problem;
        try { game = ParseManifest(text, steamapps, out problem); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidOperationException)
        {
            // One damaged manifest is left out; the rest of the library is still read.
            problems.Add($"steam: {Path.GetFileName(file)}: could not be read: {ex.Message}");
            unread.Add(fileId);
            return null;
        }
        if (problem is not null)
        {
            problems.Add($"steam: {Path.GetFileName(file)}: {problem}");
            unread.Add(fileId); // half written, or damaged: not the same as uninstalled
        }
        if (game is null) return null;
        if (_ignored.Contains(game.StoreId)) return null;
        return game;
    }

    /// <summary>
    /// One appmanifest_*.acf. Returns null for something that is not an installed game
    /// (problem says why when it is a real problem, not just "still downloading").
    /// </summary>
    public static Game? ParseManifest(string text, string steamapps, out string? problem)
    {
        problem = null;
        var doc = KeyValues.Parse(text);
        var app = doc.Root["AppState"];
        if (app is null) { problem = "no AppState block" + (doc.Error is null ? "" : ": " + doc.Error); return null; }
        string? id = app.Get("appid");
        string? name = app.Get("name");
        string? dir = app.Get("installdir");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(dir))
        {
            problem = "missing appid or installdir";
            return null;
        }
        long flags = app.GetLong("StateFlags") ?? 0;
        if ((flags & FullyInstalled) == 0) return null; // being installed for the first time
        long lastPlayed = app.GetLong("LastPlayed") ?? 0;
        return new Game
        {
            Id = Game.MakeId(GameStore.Steam, id),
            Store = GameStore.Steam,
            StoreId = id,
            Name = string.IsNullOrWhiteSpace(name) ? "Steam app " + id : name.Trim(),
            InstallDirectory = PathText.Join(steamapps, @"common\" + dir),
            Launch = new LaunchTarget(Uri: LaunchUri(id)),
            // A damaged number past year 9999 threw here and lost every Steam game of the look.
            LastPlayedUtc = lastPlayed is > 0 and <= MaxUnixSeconds ? DateTimeOffset.FromUnixTimeSeconds(lastPlayed).UtcDateTime : null,
        };
    }
}

using System.Text.Json;
using Couch.Library.Games;

namespace Couch.Library.Import;

/// <summary>
/// Installed Epic Games Store games, read from the launcher's install manifests
/// (C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests\*.item, JSON). Engines, plugins
/// and add-ons are left out. Games start through the Epic launcher's own URI, so the
/// launcher handles sign-in, updates and cloud saves. Read only.
/// </summary>
public sealed class EpicImporter : IGameImporter
{
    public const string DefaultManifestDirectory = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
    public const string RegistryKey = @"SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher";

    private readonly ILibraryFiles _files;
    private readonly IRegistryReader _registry;
    private readonly string? _manifestDirectory;

    public EpicImporter(ILibraryFiles files, IRegistryReader registry, string? manifestDirectory = null)
    {
        _files = files;
        _registry = registry;
        _manifestDirectory = manifestDirectory;
    }

    public GameStore Store => GameStore.Epic;
    public bool Experimental => false;

    /// <summary>
    /// The launcher's URI for a game. The namespace:item:app form is what the launcher's own
    /// shortcuts use; the plain app name is the fallback for manifests without catalog ids.
    /// </summary>
    public static string LaunchUri(string appName, string? catalogNamespace, string? catalogItemId)
    {
        string id = !string.IsNullOrEmpty(catalogNamespace) && !string.IsNullOrEmpty(catalogItemId)
            ? Uri.EscapeDataString(catalogNamespace) + "%3A" + Uri.EscapeDataString(catalogItemId) + "%3A" + Uri.EscapeDataString(appName)
            : Uri.EscapeDataString(appName);
        return "com.epicgames.launcher://apps/" + id + "?action=launch&silent=true";
    }

    public string ManifestDirectory()
    {
        if (_manifestDirectory is not null) return _manifestDirectory;
        // The launcher records its data folder; "Manifests" sits inside it.
        string? data = _registry.GetValue(RegistryHive.LocalMachine, RegistryKey, "AppDataPath");
        if (!string.IsNullOrWhiteSpace(data))
        {
            string dir = PathText.Join(data, "Manifests");
            if (_files.DirectoryExists(dir)) return dir;
        }
        return DefaultManifestDirectory;
    }

    public ImportResult Import()
    {
        string dir = ManifestDirectory();
        if (!_files.DirectoryExists(dir)) return ImportResult.NotInstalled(Store, "epic: not installed (no manifest folder at " + dir + ")");
        var notes = new List<string>();
        var problems = new List<string>();
        var games = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase);
        var files = _files.Files(dir, "*.item");
        int skipped = 0;
        // The launcher writes these files while it runs: one that cannot be read now is not a game
        // uninstalled. Its name does not say which game, so every Epic game is kept as it was.
        bool whole = files.Count > 0 || _files.CanList(dir);
        if (!whole) problems.Add($"epic: {dir} could not be looked at; its games are kept as they were");
        foreach (var file in files)
        {
            string text;
            try { text = _files.ReadAllText(file); }
            catch (Exception ex) { problems.Add($"epic: could not read {file}: {ex.Message}"); whole = false; continue; }
            var game = ParseManifest(text, out string? problem, out string? skipReason);
            if (problem?.StartsWith(BadJson, StringComparison.Ordinal) == true) whole = false;
            if (problem is not null) problems.Add($"epic: {Path.GetFileName(file)}: {problem}");
            if (game is null)
            {
                if (skipReason is not null) { skipped++; notes.Add($"epic: skipped {Path.GetFileName(file)}: {skipReason}"); }
                continue;
            }
            games.TryAdd(game.StoreId, game);
        }
        notes.Insert(0, $"epic: {files.Count} manifests in {dir}, {skipped} not games");
        return new(Store, true, [.. games.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)], notes, problems) { Incomplete = !whole };
    }

    private const string BadJson = "not valid JSON: ";

    /// <summary>One .item manifest; null with a skip reason for engines, plugins, add-ons and unfinished installs.</summary>
    public static Game? ParseManifest(string json, out string? problem, out string? skipReason)
    {
        problem = null;
        skipReason = null;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex) { problem = BadJson + ex.Message; return null; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { problem = "not a JSON object"; return null; }
            string? appName = Str(root, "AppName");
            string? name = Str(root, "DisplayName");
            string? location = Str(root, "InstallLocation");
            if (string.IsNullOrWhiteSpace(appName) || string.IsNullOrWhiteSpace(location))
            {
                problem = "missing AppName or InstallLocation";
                return null;
            }
            if (Bool(root, "bIsIncompleteInstall")) { skipReason = $"{appName} is not fully installed"; return null; }
            var categories = root.TryGetProperty("AppCategories", out var c) && c.ValueKind == JsonValueKind.Array
                // A category that is not text (a hand edit, a damaged file) threw and lost every Epic game.
                ? c.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "").ToList()
                : [];
            if (!categories.Contains("games", StringComparer.OrdinalIgnoreCase))
            {
                skipReason = $"{appName} is not a game ({string.Join(",", categories)})";
                return null;
            }
            string? main = Str(root, "MainGameAppName");
            if (!string.IsNullOrEmpty(main) && !string.Equals(main, appName, StringComparison.OrdinalIgnoreCase))
            {
                skipReason = $"{appName} is an add-on of {main}";
                return null;
            }
            string dir = PathText.Normalize(location);
            string? exe = Str(root, "LaunchExecutable") is { Length: > 0 } rel ? PathText.Join(dir, rel) : null;
            return new Game
            {
                Id = Game.MakeId(GameStore.Epic, appName),
                Store = GameStore.Epic,
                StoreId = appName,
                Name = string.IsNullOrWhiteSpace(name) ? appName : name.Trim(),
                InstallDirectory = dir,
                Executable = exe,
                Launch = new LaunchTarget(Uri: LaunchUri(appName, Str(root, "CatalogNamespace"), Str(root, "CatalogItemId"))),
            };
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

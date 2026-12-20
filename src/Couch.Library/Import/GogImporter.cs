using Couch.Library.Games;

namespace Couch.Library.Import;

/// <summary>
/// Installed GOG games, read from the keys GOG's installers write under
/// HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\&lt;game id&gt;. Entries that depend on another
/// game (DLC) are left out. Games start from their own executable, as the GOG installer's
/// shortcut does, so GOG Galaxy is not needed. Read only.
/// </summary>
/// <remarks>
/// When GOG Galaxy is installed its database (<see cref="GogGalaxyDatabase"/>) adds play time,
/// last played and genres to the games found in the registry. Every game installed through
/// Galaxy also gets the registry keys, so a game only the database lists as installed is
/// reported and left out rather than guessed at.
/// </remarks>
public sealed class GogImporter : IGameImporter
{
    public const string GamesKey = @"SOFTWARE\WOW6432Node\GOG.com\Games";

    private readonly ILibraryFiles _files;
    private readonly IRegistryReader _registry;
    private readonly Func<GalaxyData?> _galaxy;

    /// <param name="galaxy">Reads GOG Galaxy's database; null = none (the default reads <see cref="GogGalaxyDatabase.DefaultPath"/>).</param>
    public GogImporter(ILibraryFiles files, IRegistryReader registry, Func<GalaxyData?>? galaxy = null)
    {
        _files = files;
        _registry = registry;
        _galaxy = galaxy ?? (() => null);
    }

    /// <summary>The real Galaxy database on this PC, copied aside and read (see <see cref="GogGalaxyDatabase.ReadCopy"/>).</summary>
    public static Func<GalaxyData?> RealGalaxy(string path = GogGalaxyDatabase.DefaultPath) => () => GogGalaxyDatabase.ReadCopy(path);

    public GameStore Store => GameStore.Gog;
    public bool Experimental => false;

    public ImportResult Import()
    {
        var ids = _registry.SubKeys(RegistryHive.LocalMachine, GamesKey);
        if (ids.Count == 0)
        {
            var none = ImportResult.NotInstalled(Store, @"gog: no games (nothing under HKLM\" + GamesKey + ")");
            var empty = new List<Game>();
            var n = none.Notes.ToList();
            AddGalaxy(empty, n, []);
            return none with { Notes = n, NothingLeft = true };
        }
        var notes = new List<string>();
        var problems = new List<string>();
        var games = new List<Game>();
        int dlc = 0;
        foreach (var id in ids)
        {
            string key = GamesKey + "\\" + id;
            string? Value(string name) => _registry.GetValue(RegistryHive.LocalMachine, key, name);

            if (!string.IsNullOrWhiteSpace(Value("dependsOn"))) { dlc++; continue; }
            string? name = Value("gameName") ?? Value("startMenu");
            string? path = Value("path");
            string? exe = Value("exe");
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(exe))
            {
                problems.Add($"gog: {id} ({name}) has no path or exe in the registry");
                continue;
            }
            string dir = PathText.Normalize(path);
            exe = PathText.Normalize(exe);
            if (!_files.FileExists(exe))
            {
                problems.Add($"gog: {id} ({name}): {exe} is missing; left out");
                continue;
            }
            string? work = Value("workingDir");
            games.Add(new Game
            {
                Id = Game.MakeId(GameStore.Gog, id),
                Store = GameStore.Gog,
                StoreId = id,
                Name = string.IsNullOrWhiteSpace(name) ? "GOG game " + id : name.Trim(),
                InstallDirectory = dir,
                Executable = exe,
                Launch = new LaunchTarget(
                    Executable: exe,
                    Arguments: (Value("launchParam") ?? "").Trim(),
                    WorkingDirectory: string.IsNullOrWhiteSpace(work) ? Path.GetDirectoryName(exe) : PathText.Normalize(work)),
            });
        }
        notes.Add($"gog: {ids.Count} registry entries, {dlc} DLC");
        AddGalaxy(games, notes, problems);
        return new(Store, true, [.. games.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)], notes, problems);
    }

    private void AddGalaxy(List<Game> games, List<string> notes, List<string> problems)
    {
        GalaxyData? galaxy;
        try { galaxy = _galaxy(); }
        catch (Exception ex) { problems.Add($"gog: GOG Galaxy's database could not be read: {ex.Message}"); return; }
        if (galaxy is null) { notes.Add("gog: no GOG Galaxy database; no play time"); return; }
        notes.AddRange(galaxy.Notes.Select(n => "gog: " + n));
        int found = 0;
        for (int i = 0; i < games.Count; i++)
        {
            if (!galaxy.Games.TryGetValue(games[i].StoreId, out var gx)) continue;
            games[i] = games[i] with { StorePlayTime = gx.PlayTime, LastPlayedUtc = gx.LastPlayedUtc, Genres = gx.Genres };
            found++;
        }
        var known = games.Select(g => g.StoreId).ToHashSet(StringComparer.Ordinal);
        foreach (var gx in galaxy.Games.Values.Where(g => g.Installed && !known.Contains(g.ProductId)))
            notes.Add($"gog: Galaxy lists {gx.ProductId} ({gx.Title ?? "no title"}) as installed{(gx.InstallPath is { } p ? " in " + p : "")}, but the registry has no entry for it; left out");
        notes.Add($"gog: GOG Galaxy's database: details for {found} of {games.Count} games");
    }
}

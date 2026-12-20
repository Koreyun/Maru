using System.Text;
using Couch.Library.Games;

namespace Couch.Library.Import;

/// <summary>
/// Games installed outside any store: each folder directly inside one of the GameFolders
/// setting's folders is one game, named after the folder, started through its main .exe.
/// The main .exe is picked by rules tuned on real installs (see <see cref="PickMainExe"/>):
/// installers, uninstallers, redistributables, crash reporters and helper tools never count.
/// Read only: nothing in those folders is started, written or moved.
/// </summary>
public sealed class FolderImporter(ILibraryFiles files, IReadOnlyList<string> gameFolders) : IGameImporter
{
    /// <summary>How deep to look for the .exe (Unreal games keep it at Game\Binaries\Win64).</summary>
    public const int MaxDepth = 4;

    public GameStore Store => GameStore.Folder;
    public bool Experimental => false;

    // Folders that hold no game executable worth starting.
    private static readonly HashSet<string> SkipDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "_Redist", "Redist", "_CommonRedist", "CommonRedist", "Redistributables", "DirectX", "DirectXRedist",
        "vcredist", "Support", "Installer", "Installers", "__Installer", "_Installer", "Engine", "Prereqs",
        "Prerequisites", "EasyAntiCheat", "BattlEye", "Tools", "Tool", "Docs", "Manual", "Soundtrack", "OST",
    };

    // Parts of file names that mark a helper, never the game.
    private static readonly string[] SkipNameParts =
    [
        "unins", "uninstall", "setup", "install", "redist", "vcredist", "vc_redist", "dxweb", "dxsetup",
        "directx", "dotnet", "crash", "report", "helper", "updater", "quicksfv", "imgui", "prereq",
        "easyanticheat", "battleye", "cefprocess", "webhelper", "unitycrashhandler", "notification",
        "touchup", "cleanup", "benchmark", "server",
    ];

    public ImportResult Import()
    {
        var games = new List<Game>();
        var notes = new List<string>();
        var problems = new List<string>();
        var unreachable = new List<string>();
        bool anyFolder = false;
        foreach (string configured in gameFolders)
        {
            string root = PathText.Normalize(Environment.ExpandEnvironmentVariables(configured));
            if (!files.DirectoryExists(root))
            {
                problems.Add($"folder: {root} not found");
                unreachable.Add(root);
                continue;
            }
            anyFolder = true;
            foreach (string dir in files.Directories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(dir);
                var pick = PickMainExe(files, dir);
                if (pick.Exe is null && !files.CanList(dir))
                {
                    // Access refused for a moment (an updater, a store moving it): that is not "no
                    // game here", so the game is kept as it was, as for a drive that is not there.
                    // It is looked at again at the next scan.
                    problems.Add($"folder: {name} could not be looked at just now; kept as it was");
                    unreachable.Add(PathText.Normalize(dir));
                    continue;
                }
                if (pick.Exe is null)
                {
                    notes.Add($"folder: skipped {name}: no game .exe found");
                    continue;
                }
                if (pick.Unsure) notes.Add($"folder: {name}: not sure which .exe starts the game; picked {Path.GetFileName(pick.Exe)} over {Path.GetFileName(pick.RunnerUp!)}");
                string id = PathText.Normalize(dir);
                games.Add(new Game
                {
                    Id = Game.MakeId(GameStore.Folder, id.ToLowerInvariant()),
                    Store = GameStore.Folder,
                    StoreId = id,
                    Name = name.Trim(),
                    InstallDirectory = id,
                    Executable = pick.Exe,
                    Launch = new LaunchTarget(Executable: pick.Exe, WorkingDirectory: Path.GetDirectoryName(pick.Exe)),
                });
            }
        }
        if (gameFolders.Count == 0) return ImportResult.NotInstalled(Store, "folder: no GameFolders set") with { NothingLeft = true };
        notes.Insert(0, $"folder: {games.Count} games in {string.Join(", ", gameFolders)}");
        // StoreFound even when no folder could be read, so the unreachable roots are honoured
        // instead of the whole store being skipped; games in reachable folders still update.
        return new ImportResult(Store, anyFolder || unreachable.Count > 0, games, notes, problems) { UnreachableRoots = unreachable };
    }

    public sealed record ExePick(string? Exe, bool Unsure, string? RunnerUp);

    /// <summary>
    /// Scores every candidate .exe and returns the best. A candidate near the top of the
    /// folder, named like the folder, wins; Unreal's "-Win64-Shipping" exe counts only when
    /// there is no small starter .exe at the top (the starter hands over to it, and exit
    /// tracking follows the whole folder anyway).
    /// </summary>
    public static ExePick PickMainExe(ILibraryFiles files, string gameDir)
    {
        var ordered = Ranked(files, gameDir, helpers: false);
        if (ordered.Count == 0) return new ExePick(null, false, null);
        bool unsure = ordered.Count > 1 && ordered[0].Score == ordered[1].Score;
        return new ExePick(ordered[0].Path, unsure, ordered.Count > 1 ? ordered[1].Path : null);
    }

    /// <summary>The most programs <see cref="LaunchCandidates"/> lists.</summary>
    public const int MaxCandidates = 40;

    // Parts of file names that never start a game, not even when chosen by hand.
    private static readonly string[] NeverStartParts =
    [
        "unins", "uninstall", "setup", "install", "redist", "vcredist", "vc_redist", "dxweb", "dxsetup",
        "directx", "dotnet", "prereq", "crash", "unitycrashhandler", "cefprocess", "webhelper", "quicksfv",
    ];

    /// <summary>
    /// Every program in the game's folder a person might start it with (Change launch file), best
    /// first by the same rules as <see cref="PickMainExe"/>, so its pick leads. Unlike the pick it
    /// keeps launchers, servers, benchmarks and other helpers (last), because a person choosing by
    /// hand may want one; installers, uninstallers, redistributables and crash reporters never
    /// count. Read only, at most <see cref="MaxCandidates"/>.
    /// </summary>
    public static IReadOnlyList<string> LaunchCandidates(ILibraryFiles files, string gameDir) =>
        [.. Ranked(files, gameDir, helpers: true).Select(s => s.Path).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxCandidates)];

    private static List<(string Path, int Score, int Depth)> Ranked(ILibraryFiles files, string gameDir, bool helpers)
    {
        string folderKey = Key(Path.GetFileName(gameDir.TrimEnd('\\', '/')));
        string firstWord = Key(Path.GetFileName(gameDir.TrimEnd('\\', '/')).Split(' ', '-', '_', '.').FirstOrDefault(w => w.Length > 0) ?? "");
        var scored = new List<(string Path, int Score, int Depth)>();
        foreach (var (exe, depth) in Executables(files, gameDir, 0))
        {
            string name = Path.GetFileNameWithoutExtension(exe);
            string key = Key(name);
            int score = 0;
            if (SkipNameParts.Any(p => Marks(p, key, folderKey)))
            {
                if (!helpers || NeverStartParts.Any(p => Marks(p, key, folderKey))) continue;
                score -= 100; // a helper: listed, after every program the pick would consider
            }
            if (depth == 0) score += 3;
            score -= depth;
            if (Similar(key, folderKey, firstWord)) score += 4;
            if (name.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase)) score += 2;
            if (key == "launcher") score -= 2;
            scored.Add((exe, score, depth));
        }
        return [.. scored.OrderByDescending(s => s.Score).ThenBy(s => s.Depth).ThenBy(s => s.Path.Length)];
    }

    /// <summary>
    /// The part marks this program as a helper. Not when it stands in the game's own name and the
    /// program is named after the game: "crash" in CrashBandicoot4.exe, "server" in Observer.exe.
    /// </summary>
    private static bool Marks(string part, string exeKey, string folderKey)
    {
        string p = Key(part);
        if (!exeKey.Contains(p, StringComparison.Ordinal)) return false;
        const string shipping = "win64shipping";
        string own = exeKey.EndsWith(shipping, StringComparison.Ordinal) ? exeKey[..^shipping.Length] : exeKey;
        bool named = own.Length > p.Length && folderKey.Contains(p, StringComparison.Ordinal)
            && (folderKey.Contains(own, StringComparison.Ordinal) || own.Contains(folderKey, StringComparison.Ordinal));
        return !named;
    }

    private static IEnumerable<(string Path, int Depth)> Executables(ILibraryFiles files, string dir, int depth)
    {
        foreach (var f in files.Files(dir, "*.exe")) yield return (f, depth);
        if (depth >= MaxDepth) yield break;
        foreach (var sub in files.Directories(dir))
        {
            if (SkipDirectories.Contains(Path.GetFileName(sub))) continue;
            foreach (var e in Executables(files, sub, depth + 1)) yield return e;
        }
    }

    /// <summary>Letters and digits only, lower case: "Overcooked! All You Can Eat" ->
    /// "overcookedallyoucaneat".</summary>
    private static string Key(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    private static bool Similar(string exeKey, string folderKey, string firstWordKey) =>
        exeKey.Length >= 3 && (
            folderKey.Contains(exeKey, StringComparison.Ordinal) ||
            exeKey.Contains(folderKey, StringComparison.Ordinal) ||
            (firstWordKey.Length >= 3 && exeKey.StartsWith(firstWordKey, StringComparison.Ordinal)));
}

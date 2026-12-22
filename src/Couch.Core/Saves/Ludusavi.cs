using System.Globalization;
using System.Text.Json;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Saves;

/// <summary>What Ludusavi printed and how it ended.</summary>
public sealed record LudusaviRun(int ExitCode, string Output, string Errors)
{
    public static LudusaviRun Failed(string why) => new(-1, "", why);
}

/// <summary>
/// Runs ludusavi.exe with arguments and waits for it (Platform.Windows: a hidden process, its
/// output read; fakes in tests). Never started while a game runs (SaveBackups decides).
/// </summary>
public interface ILudusaviRunner
{
    Task<LudusaviRun> RunAsync(string exe, IReadOnlyList<string> arguments, CancellationToken cancel);
}

/// <summary>A game as Ludusavi is asked about it: its name in the library, and its Steam app id when
/// it has one.</summary>
public sealed record SaveTitle(string Name, string? SteamId = null);

/// <summary>One backup Ludusavi keeps for a game (the `backups` command): its id, when, a note, and
/// whether it is locked.</summary>
public sealed record SaveBackup(string Id, DateTime WhenUtc, string? Comment, bool Locked);

/// <summary>What a backup or a restore did, in words for the toast and the log.</summary>
public sealed record SaveResult(bool Ok, string Toast, string Line, int Files = 0, long Bytes = 0)
{
    public static SaveResult Refused(string toast, string line) => new(false, toast, line);
}

/// <summary>
/// Ludusavi's command line, as its own documentation gives it.
/// Pure: the arguments, and the reading of its --api JSON.
/// <list type="bullet">
/// <item>backup: "ludusavi.exe backup [OPTIONS] [GAMES]...", with --force ("Don't ask for confirmation") and --api ("Print information to stdout in machine-readable JSON").</item>
/// <item>restore: the same, plus --backup ("Restore a specific backup, using an ID returned by the `backups` command. This is only valid when restoring a single game").</item>
/// <item>backups: "ludusavi.exe backups [OPTIONS] [GAMES]...", listing each game's backups.</item>
/// <item>find: with --steam-id ("Steam ID -> GOG ID -> Lutris ID -> exact names -> normalized names"), so a Steam game is asked for by the name Ludusavi's manifest gives it.</item>
/// </list>
/// The docs warn: "in some error conditions, there may not be any JSON output, so you should
/// check if stdout was blank before trying to parse it", and stderr may hold warnings: both are
/// handled (an empty or unreadable answer is a failure, stderr is logged).
/// </summary>
public static class LudusaviCli
{
    public static IReadOnlyList<string> Backup(string game) => ["backup", "--force", "--api", game];

    public static IReadOnlyList<string> Restore(string game, string? backupId = null) =>
        backupId is { Length: > 0 } id ? ["restore", "--force", "--api", "--backup", id, game] : ["restore", "--force", "--api", game];

    public static IReadOnlyList<string> Backups(string game) => ["backups", "--api", game];

    public static IReadOnlyList<string> FindBySteamId(string steamId) => ["find", "--api", "--steam-id", steamId];

    public static IReadOnlyList<string> FindByName(string name) => ["find", "--api", "--normalized", name];

    /// <summary>The games named in an answer's "games" object (find: the matches, best first as
    /// Ludusavi orders them).</summary>
    public static IReadOnlyList<string> GameNames(string json)
    {
        using var doc = Parse(json);
        if (doc?.RootElement.TryGetProperty("games", out var games) != true || games.ValueKind != JsonValueKind.Object) return [];
        return [.. games.EnumerateObject().Select(g => g.Name)];
    }

    /// <summary>
    /// A backup's or a restore's answer: the overall counts ("processedGames", "processedBytes"),
    /// the files processed for the game, and the errors ("someGamesFailed", "unknownGames").
    /// </summary>
    public static (bool Ok, int Files, long Bytes, string Problem) Operation(string json, string game)
    {
        using var doc = Parse(json);
        if (doc is null) return (false, 0, 0, "Ludusavi gave no answer");
        var root = doc.RootElement;
        string problem = "";
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
        {
            if (errors.TryGetProperty("unknownGames", out var unknown) && unknown.ValueKind == JsonValueKind.Array && unknown.GetArrayLength() > 0)
                problem = $"Ludusavi does not know {string.Join(", ", unknown.EnumerateArray().Select(u => u.GetString()))}";
            else if (errors.TryGetProperty("someGamesFailed", out var failed) && failed.ValueKind == JsonValueKind.True)
                problem = "some files could not be copied";
        }
        int files = 0;
        bool failedFile = false;
        if (root.TryGetProperty("games", out var games) && games.ValueKind == JsonValueKind.Object)
        {
            foreach (var g in games.EnumerateObject())
            {
                if (!g.Value.TryGetProperty("files", out var f) || f.ValueKind != JsonValueKind.Object) continue;
                foreach (var file in f.EnumerateObject())
                {
                    bool ignored = file.Value.TryGetProperty("ignored", out var i) && i.ValueKind == JsonValueKind.True;
                    bool fail = file.Value.TryGetProperty("failed", out var x) && x.ValueKind == JsonValueKind.True;
                    if (fail) failedFile = true;
                    if (!ignored && !fail) files++;
                }
            }
        }
        long bytes = 0;
        if (root.TryGetProperty("overall", out var overall) && overall.ValueKind == JsonValueKind.Object
            && overall.TryGetProperty("processedBytes", out var pb) && pb.ValueKind == JsonValueKind.Number) bytes = pb.GetInt64();
        if (problem.Length == 0 && failedFile) problem = "some files could not be copied";
        return (problem.Length == 0, files, bytes, problem);
    }

    /// <summary>The `backups` answer for one game: its backups, newest first.</summary>
    public static IReadOnlyList<SaveBackup> BackupList(string json, string game)
    {
        using var doc = Parse(json);
        if (doc?.RootElement.TryGetProperty("games", out var games) != true || games.ValueKind != JsonValueKind.Object) return [];
        var list = new List<SaveBackup>();
        foreach (var g in games.EnumerateObject())
        {
            if (!string.Equals(g.Name, game, StringComparison.OrdinalIgnoreCase) && games.EnumerateObject().Count() > 1) continue;
            if (!g.Value.TryGetProperty("backups", out var backups) || backups.ValueKind != JsonValueKind.Array) continue;
            foreach (var b in backups.EnumerateArray())
            {
                string? id = b.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (id is null || !b.TryGetProperty("when", out var w) || w.GetString() is not { } text
                    || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when)) continue;
                string? comment = b.TryGetProperty("comment", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                bool locked = b.TryGetProperty("locked", out var l) && l.ValueKind == JsonValueKind.True;
                list.Add(new SaveBackup(id, DateTime.SpecifyKind(when, DateTimeKind.Utc), comment, locked));
            }
        }
        return [.. list.OrderByDescending(b => b.WhenUtc)];
    }

    private static JsonDocument? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>"1.2 MB", "340 KB": a backup's size for a toast.</summary>
    public static string Size(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => (bytes / (1024.0 * 1024 * 1024)).ToString("0.#", CultureInfo.InvariantCulture) + " GB",
        >= 1024L * 1024 => (bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
        >= 1024 => (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB",
        _ => bytes.ToString(CultureInfo.InvariantCulture) + " bytes",
    };
}

/// <summary>
/// Where ludusavi.exe is looked for, in order: the LudusaviPath setting, PATH, then the places
/// Windows' package managers put programs for the current user (winget's Links folder, Scoop's
/// shims, Cargo's bin folder) and a Ludusavi folder under Program Files. Ludusavi's own
/// installation page names winget, Scoop and Cargo, and says it is portable ("simply download it
/// and put it anywhere"), so a copy anywhere else is found through the setting.
/// </summary>
public static class LudusaviFinder
{
    public const string ExeName = "ludusavi.exe";

    /// <summary>Where to get it, said on the couch and in the desk window when it is missing.</summary>
    public static string HowToGet => "Ludusavi is a free program that backs up game saves. Install it on the desk with \"winget install -e --id mtkennerly.ludusavi\" (or Scoop, or from its GitHub releases). If " + Brand.AppName + " does not find it, switch on "
        + Couch.Core.Settings.SettingsCatalog.WayTo(nameof(Couch.Core.Settings.CouchSettings.BackUpSavesAfterPlay)) + ", then set "
        + Couch.Core.Settings.SettingsCatalog.Get(nameof(Couch.Core.Settings.CouchSettings.LudusaviPath)).Label + " below it.";

    public static IReadOnlyList<string> Candidates(string? setting, string? pathVariable, string? localAppData, string? userProfile, string? programFiles)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(setting)) list.Add(setting.Trim().Trim('"'));
        foreach (var dir in (pathVariable ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            list.Add(Path.Combine(dir.Trim('"'), ExeName));
        if (!string.IsNullOrEmpty(localAppData)) list.Add(Path.Combine(localAppData, "Microsoft", "WinGet", "Links", ExeName));
        if (!string.IsNullOrEmpty(userProfile))
        {
            list.Add(Path.Combine(userProfile, "scoop", "shims", ExeName));
            list.Add(Path.Combine(userProfile, ".cargo", "bin", ExeName));
        }
        if (!string.IsNullOrEmpty(programFiles)) list.Add(Path.Combine(programFiles, "Ludusavi", ExeName));
        return list;
    }

    /// <summary>The first candidate that exists, or null.</summary>
    public static string? Find(IEnumerable<string> candidates, Func<string, bool> exists) =>
        candidates.FirstOrDefault(c => { try { return exists(c); } catch { return false; } });
}

/// <summary>
/// Save backups through Ludusavi: back up a game's saves when
/// its session ends (BackUpSavesAfterPlay) or when asked (X, Back up saves now), list its backups
/// by date, and restore one (X, Restore saves..., after a confirm). Never while a game runs: the
/// game might be writing its saves. One run at a time. Every run logs the command, the outcome and
/// Ludusavi's own errors.
/// </summary>
public sealed class SaveBackups(ILudusaviRunner runner, Func<string?> exe, Func<bool> gameRunning, ILogger log)
{
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>ludusavi.exe was found (else the X choices say where to get it).</summary>
    public bool Available => exe() is not null;

    /// <summary>A game runs: nothing is backed up or restored now.</summary>
    public bool GameRunning => gameRunning();

    public Task<SaveResult> BackupAsync(SaveTitle game, CancellationToken cancel = default) => Run(game, "back up", async (path, name) =>
    {
        var run = await Call(path, LudusaviCli.Backup(name), cancel).ConfigureAwait(false);
        var (ok, files, bytes, problem) = LudusaviCli.Operation(run.Output, name);
        if (run.ExitCode != 0 && ok) { ok = false; problem = $"Ludusavi ended with code {run.ExitCode}"; }
        return ok
            ? new SaveResult(true, files == 0 ? $"{game.Name}: no saves found to back up" : $"{game.Name}: saves backed up ({files} file{(files == 1 ? "" : "s")}, {LudusaviCli.Size(bytes)})",
                $"saves: {game.Name} backed up as \"{name}\": {files} files, {bytes} bytes", files, bytes)
            : new SaveResult(false, $"{game.Name}: the saves could not be backed up", $"saves: {game.Name} (\"{name}\") not backed up: {problem}");
    }, cancel);

    public Task<SaveResult> RestoreAsync(SaveTitle game, string? backupId, CancellationToken cancel = default) => Run(game, "restore", async (path, name) =>
    {
        var run = await Call(path, LudusaviCli.Restore(name, backupId), cancel).ConfigureAwait(false);
        var (ok, files, bytes, problem) = LudusaviCli.Operation(run.Output, name);
        if (run.ExitCode != 0 && ok) { ok = false; problem = $"Ludusavi ended with code {run.ExitCode}"; }
        return ok
            ? new SaveResult(true, $"{game.Name}: saves restored ({files} file{(files == 1 ? "" : "s")})", $"saves: {game.Name} restored from {backupId ?? "the latest backup"}: {files} files, {bytes} bytes", files, bytes)
            : new SaveResult(false, $"{game.Name}: the saves could not be restored", $"saves: {game.Name} (\"{name}\") not restored from {backupId ?? "the latest backup"}: {problem}");
    }, cancel);

    /// <summary>The game's backups, newest first (empty when there are none, Ludusavi is missing or a
    /// game runs).</summary>
    public async Task<IReadOnlyList<SaveBackup>> ListAsync(SaveTitle game, CancellationToken cancel = default)
    {
        if (exe() is not { } path || gameRunning()) return [];
        await _one.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            string name = await NameFor(path, game, cancel).ConfigureAwait(false);
            var run = await Call(path, LudusaviCli.Backups(name), cancel).ConfigureAwait(false);
            var list = LudusaviCli.BackupList(run.Output, name);
            log.Line($"saves: {game.Name} (\"{name}\") has {list.Count} backup(s)");
            return list;
        }
        finally { _one.Release(); }
    }

    private async Task<SaveResult> Run(SaveTitle game, string what, Func<string, string, Task<SaveResult>> body, CancellationToken cancel)
    {
        if (exe() is not { } path)
            return SaveResult.Refused("Ludusavi is not installed", $"saves: cannot {what} {game.Name}: ludusavi.exe not found");
        if (gameRunning())
            return SaveResult.Refused("Saves are backed up once the game has closed", $"saves: not {what} {game.Name} now: a game is running (never during a game)");
        await _one.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // A game started while this one waited its turn behind another backup.
            if (gameRunning())
                return SaveResult.Refused("Saves are backed up once the game has closed", $"saves: not {what} {game.Name} now: a game started meanwhile (never during a game)");
            string name = await NameFor(path, game, cancel).ConfigureAwait(false);
            var result = await body(path, name).ConfigureAwait(false);
            if (result.Ok) log.Line(result.Line); else log.Warn(result.Line);
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log.Warn($"saves: {what} {game.Name} failed: {ex.GetType().Name}: {ex.Message}");
            return new SaveResult(false, $"{game.Name}: the saves could not be {(what == "restore" ? "restored" : "backed up")}", ex.Message);
        }
        finally { _one.Release(); }
    }

    /// <summary>The name Ludusavi's manifest gives the game: found by its Steam id when it has one,
    /// else by its name; its own name when Ludusavi finds nothing.</summary>
    private async Task<string> NameFor(string path, SaveTitle game, CancellationToken cancel)
    {
        var args = game.SteamId is { Length: > 0 } id ? LudusaviCli.FindBySteamId(id) : LudusaviCli.FindByName(game.Name);
        var run = await Call(path, args, cancel).ConfigureAwait(false);
        var names = LudusaviCli.GameNames(run.Output);
        if (names.Count == 0)
        {
            log.Line($"saves: Ludusavi found no entry for {game.Name}{(game.SteamId is { } s ? $" (Steam {s})" : "")}; asking by the library's name");
            return game.Name;
        }
        return names[0];
    }

    private async Task<LudusaviRun> Call(string path, IReadOnlyList<string> args, CancellationToken cancel)
    {
        log.Line($"saves: ludusavi {string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
        var run = await runner.RunAsync(path, args, cancel).ConfigureAwait(false);
        if (run.Errors.Trim().Length > 0) log.Line($"saves: ludusavi said (stderr): {run.Errors.Trim()}");
        if (run.ExitCode != 0) log.Line($"saves: ludusavi ended with code {run.ExitCode}");
        return run;
    }
}

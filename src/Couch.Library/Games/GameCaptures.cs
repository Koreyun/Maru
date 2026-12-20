using System.Text.RegularExpressions;

namespace Couch.Library.Games;

/// <summary>Where screenshots are looked for: Steam's folder, and the Videos folder (Xbox Game Bar's Captures, NVIDIA's per-game folders).</summary>
public sealed record CaptureFolders(string? SteamPath, string? VideosPath)
{
    public static CaptureFolders None { get; } = new(null, null);
}

/// <summary>
/// Your own screenshots of a game, for its page: read from
/// the PC only, nothing goes online.
///   Steam: userdata\&lt;account&gt;\760\remote\&lt;app id&gt;\screenshots (every account on the PC).
///   Xbox Game Bar: Videos\Captures, files named after the window.
///   NVIDIA: Videos\&lt;game name&gt;\ (ShadowPlay's folder per game, its pictures only).
/// Pictures only (png, jpg), newest first, at most <see cref="Most"/>. Names are compared without
/// case, spaces or punctuation, so "MarvelRivals" is Marvel Rivals.
/// </summary>
public static class GameCaptures
{
    public const int Most = 24;

    private static readonly string[] Pictures = [".png", ".jpg", ".jpeg"];

    public static IReadOnlyList<string> Find(Game game, CaptureFolders where) => [.. FindTaken(game, where).Select(x => x.Path)];

    /// <summary>The same, each with when it was taken (the file's time), read once here off the interface thread.</summary>
    public static IReadOnlyList<(string Path, DateTime TakenUtc)> FindTaken(Game game, CaptureFolders where)
    {
        var found = new List<string>();
        try
        {
            if (game.Store == GameStore.Steam && where.SteamPath is { } steam && game.StoreId.All(char.IsAsciiDigit))
            {
                string userdata = Path.Combine(steam, "userdata");
                if (Directory.Exists(userdata))
                    foreach (var account in Directory.EnumerateDirectories(userdata))
                        found.AddRange(PicturesIn(Path.Combine(account, "760", "remote", game.StoreId, "screenshots"), deep: false));
            }
            if (where.VideosPath is { } videos && Directory.Exists(videos))
            {
                string name = Key(game.Name);
                if (name.Length >= 3)
                {
                    found.AddRange(PicturesIn(Path.Combine(videos, "Captures"), deep: false).Where(f => GameBarFileIsFor(Path.GetFileNameWithoutExtension(f), game.Name)));
                    foreach (var dir in Directory.EnumerateDirectories(videos))
                        if (Key(Path.GetFileName(dir)) == name) found.AddRange(PicturesIn(dir, deep: true));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return found.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(f => (f, t: SafeTime(f)))
            .OrderByDescending(x => x.t)
            .Take(Most)
            .Select(x => (x.f, x.t))
            .ToList();
    }

    /// <summary>
    /// Every game's captures in one walk (the screensaver, the link): Videos\Captures and the Videos
    /// folders are listed once for all the games, not once a game as <see cref="FindTaken"/> does.
    /// Each game's list as FindTaken gives it: newest first, at most <see cref="Most"/>.
    /// </summary>
    public static IReadOnlyList<(Game Game, string Path, DateTime TakenUtc)> FindTakenAll(IEnumerable<Game> games, CaptureFolders where)
    {
        var list = games.ToList();
        var byGame = list.ToDictionary(g => g, _ => new List<string>());
        try
        {
            if (where.SteamPath is { } steam && Directory.Exists(Path.Combine(steam, "userdata")))
            {
                var accounts = Directory.EnumerateDirectories(Path.Combine(steam, "userdata")).ToList();
                foreach (var g in list.Where(g => g.Store == GameStore.Steam && g.StoreId.Length > 0 && g.StoreId.All(char.IsAsciiDigit)))
                    foreach (var account in accounts)
                        byGame[g].AddRange(PicturesIn(Path.Combine(account, "760", "remote", g.StoreId, "screenshots"), deep: false));
            }
            if (where.VideosPath is { } videos && Directory.Exists(videos))
            {
                var bar = PicturesIn(Path.Combine(videos, "Captures"), deep: false);
                var folders = Directory.EnumerateDirectories(videos).ToLookup(d => Key(Path.GetFileName(d)));
                foreach (var g in list)
                {
                    string name = Key(g.Name);
                    if (name.Length < 3) continue;
                    byGame[g].AddRange(bar.Where(f => GameBarFileIsFor(Path.GetFileNameWithoutExtension(f), g.Name)));
                    foreach (var dir in folders[name]) byGame[g].AddRange(PicturesIn(dir, deep: true));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return [.. byGame.SelectMany(kv => kv.Value.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(f => (Game: kv.Key, Path: f, TakenUtc: SafeTime(f)))
            .OrderByDescending(x => x.TakenUtc).Take(Most))];
    }

    /// <summary>A Game Bar file is the window's title, then the date and time: is that title this game (or its launcher)?</summary>
    public static bool GameBarFileIsFor(string stem, string gameName)
    {
        string title = Regex.Replace(stem, @"\s+\d{4}-\d{2}-\d{2}\s.*$", "");
        string t = Words(title), g = Words(gameName);
        if (g.Length < 3) return false;
        if (t == g) return true;
        if (!t.StartsWith(g + " ", StringComparison.Ordinal)) return false;
        // "Portal 2" and "Hades II" are other games, not more words on this one's window; "Minecraft 1.21.1" is a version.
        string[] more = t[(g.Length + 1)..].Split(' ');
        return !(SequelNumber.IsMatch(more[0]) && (more.Length == 1 || !more[1].All(char.IsDigit)));
    }

    private static readonly Regex SequelNumber = new(@"^(\d{1,2}|ii|iii|iv|v|vi|vii|viii|ix|x|xi|xii|xiii|xiv|xv|xvi)$", RegexOptions.CultureInvariant);

    private static IEnumerable<string> PicturesIn(string dir, bool deep)
    {
        if (!Directory.Exists(dir)) return [];
        try
        {
            return Directory.EnumerateFiles(dir, "*", deep ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .Where(f => Pictures.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static DateTime SafeTime(string f)
    {
        try { return File.GetLastWriteTimeUtc(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }

    /// <summary>Lower case, letters and digits only.</summary>
    private static string Key(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Lower case words of letters and digits, one space apart.</summary>
    private static string Words(string s) => Regex.Replace(Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+", " "), @"\s+", " ").Trim();
}

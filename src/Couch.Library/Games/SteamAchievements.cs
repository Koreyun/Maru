using System.Text;

namespace Couch.Library.Games;

/// <summary>One achievement, in English as Steam's schema gives it.</summary>
/// <param name="ApiName">Steam's own name for it (the schema's "name"), for the global percentages.</param>
public sealed record Achievement(string Name, string Description, DateTime? UnlockedUtc, string ApiName = "");

/// <summary>Where a game's achievements stand for you.</summary>
/// <param name="Latest">The newest unlocked, newest first (at most three).</param>
/// <param name="Next">Some still locked, in Steam's order, hidden ones left out so nothing is spoiled
/// (at most three).</param>
public sealed record AchievementSummary(int Unlocked, int Total, IReadOnlyList<Achievement> Latest, IReadOnlyList<Achievement> Next)
{
    /// <summary>Every one you have unlocked (for the rarest among them).</summary>
    public IReadOnlyList<Achievement> AllUnlocked { get; init; } = [];

    public double Fraction => Total == 0 ? 0 : (double)Unlocked / Total;
}

/// <summary>
/// A Steam game's achievements from the files Steam keeps on the PC: no key, no sign-in, nothing
/// online. Steam writes them in its binary KeyValues form:
///   appcache\stats\UserGameStatsSchema_&lt;app&gt;.bin every achievement: stat id, bit, name,
///   English name and description, hidden.
///   appcache\stats\UserGameStats_&lt;account&gt;_&lt;app&gt;.bin per stat id a "data" bit field and
///   "AchievementTimes" (bit -> unix time).
/// With several Steam accounts on the PC the newest stats file is read (the one who played last).
/// Null when Steam has no schema for the game or no stats for any account (never played, or no achievements).
/// </summary>
public static class SteamAchievements
{
    public const int Shown = 3;

    public static AchievementSummary? Read(string steamPath, string appId)
    {
        if (appId.Length == 0 || !appId.All(char.IsAsciiDigit)) return null;
        string dir = Path.Combine(steamPath, "appcache", "stats");
        try
        {
            string schemaFile = Path.Combine(dir, $"UserGameStatsSchema_{appId}.bin");
            if (!File.Exists(schemaFile) || !Directory.Exists(dir)) return null;
            var stats = Directory.EnumerateFiles(dir, $"UserGameStats_*_{appId}.bin")
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (stats is null) return null;
            return Summarise(KeyValuesBinary.Read(File.ReadAllBytes(schemaFile)), KeyValuesBinary.Read(File.ReadAllBytes(stats)), appId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>The summary from the two parsed files (public for tests).</summary>
    public static AchievementSummary? Summarise(KeyValuesBinary.Node schema, KeyValuesBinary.Node user, string appId)
    {
        var game = schema.Child(appId) ?? schema.Children.FirstOrDefault();
        var statsNode = game?.Child("stats");
        if (statsNode is null) return null;
        var cache = user.Child("cache") ?? user;
        var unlocked = new List<Achievement>();
        var locked = new List<Achievement>();
        foreach (var stat in statsNode.Children)
        {
            var type = stat.Child("type");
            bool achievements = type?.Text is { } t ? t.Equals("ACHIEVEMENTS", StringComparison.OrdinalIgnoreCase) : type?.Int is 4 or 5;
            if (!achievements || stat.Child("bits") is not { } bits) continue;
            var mine = cache.Child(stat.Name);
            long data = mine?.Child("data")?.Int ?? 0;
            var times = mine?.Child("AchievementTimes");
            foreach (var bit in bits.Children)
            {
                if (!int.TryParse(bit.Name, out int b) || b is < 0 or > 31) continue;
                var display = bit.Child("display");
                string name = English(display?.Child("name")) ?? bit.Child("name")?.Text ?? "";
                string desc = English(display?.Child("desc")) ?? "";
                bool hidden = (display?.Child("hidden")?.Int ?? display?.Child("hidden")?.TextInt) is 1;
                bool done = (data & (1L << b)) != 0;
                if (done)
                {
                    long? when = times?.Child(bit.Name)?.Int;
                    unlocked.Add(new Achievement(name, desc, when is > 0 ? DateTimeOffset.FromUnixTimeSeconds(when.Value).UtcDateTime : null, bit.Child("name")?.Text ?? ""));
                }
                else if (!hidden) locked.Add(new Achievement(name, desc, null));
                else locked.Add(new Achievement("", "", null)); // counted, never shown
            }
        }
        int total = unlocked.Count + locked.Count;
        if (total == 0) return null;
        return new AchievementSummary(unlocked.Count, total,
            unlocked.OrderByDescending(a => a.UnlockedUtc ?? DateTime.MinValue).Take(Shown).ToList(),
            locked.Where(a => a.Name.Length > 0).Take(Shown).ToList()) { AllUnlocked = unlocked };
    }

    /// <summary>A localised text node: its "english" value, else a plain string.</summary>
    private static string? English(KeyValuesBinary.Node? n) =>
        n is null ? null : n.Text ?? n.Child("english")?.Text;
}

/// <summary>
/// How rare each achievement is: Steam's public global percentages
/// (ISteamUserStats/GetGlobalAchievementPercentagesForApp, no key, no sign-in), kept on disk a week.
/// </summary>
public sealed class SteamAchievementRarity(HttpClient http, Couch.Library.Metadata.SteamStoreCache cache, Serilog.ILogger log)
{
    public static readonly TimeSpan Fresh = TimeSpan.FromDays(7);

    public static string DefaultDirectory(Couch.Core.IO.IAppPaths paths) => Path.Combine(paths.DataDirectory, "cache", "steamrarity");

    public static string UrlFor(string appId) =>
        $"https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v0002/?gameid={Uri.EscapeDataString(appId)}&format=json";

    /// <summary>Steam's name for each achievement and the share of players who have it (0 to 100);
    /// empty when Steam did not answer.</summary>
    public async Task<IReadOnlyDictionary<string, double>> PercentagesAsync(string appId, CancellationToken ct = default)
    {
        if (appId.Length == 0 || !appId.All(char.IsAsciiDigit)) return new Dictionary<string, double>();
        string key = "rarity:" + appId;
        string? body = cache.Get(key);
        if (body is null)
        {
            try
            {
                using var r = await http.GetAsync(UrlFor(appId), ct).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode) { Couch.Core.Logging.LogExtensions.Line(log, $"achievements: Steam answered {(int)r.StatusCode} for app {appId}'s percentages"); return new Dictionary<string, double>(); }
                body = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!Couch.Library.Metadata.SteamStoreCache.IsAnswer(body)) return new Dictionary<string, double>();
                cache.Put(key, body);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                Couch.Core.Logging.LogExtensions.Line(log, $"achievements: Steam could not be reached for app {appId}'s percentages ({ex.GetType().Name})");
                return new Dictionary<string, double>();
            }
        }
        return Parse(body);
    }

    public static IReadOnlyDictionary<string, double> Parse(string json)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("achievementpercentages", out var ap) || !ap.TryGetProperty("achievements", out var list)
                || list.ValueKind != System.Text.Json.JsonValueKind.Array) return map;
            foreach (var a in list.EnumerateArray())
            {
                if (!a.TryGetProperty("name", out var n) || n.GetString() is not { Length: > 0 } name || !a.TryGetProperty("percent", out var p)) continue;
                double v = p.ValueKind == System.Text.Json.JsonValueKind.Number ? p.GetDouble()
                    : double.TryParse(p.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : double.NaN;
                if (!double.IsNaN(v)) map[name] = v;
            }
        }
        catch (System.Text.Json.JsonException) { }
        return map;
    }

    /// <summary>The rarest of yours, with its share of players; null without percentages for any of
    /// them.</summary>
    public static (Achievement Achievement, double Percent)? Rarest(AchievementSummary summary, IReadOnlyDictionary<string, double> percent) =>
        summary.AllUnlocked.Where(a => a.ApiName.Length > 0 && percent.ContainsKey(a.ApiName))
            .Select(a => (a, percent[a.ApiName])).OrderBy(x => x.Item2).Cast<(Achievement, double)?>().FirstOrDefault();
}

/// <summary>Valve's binary KeyValues (the appcache\stats files): nested nodes of strings and
/// numbers.</summary>
public static class KeyValuesBinary
{
    public sealed class Node(string name)
    {
        public string Name { get; } = name;
        public string? Text { get; init; }
        public long? Int { get; init; }
        public List<Node> Children { get; } = [];
        public Node? Child(string name) => Children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        /// <summary>A number written as text ("1").</summary>
        public long? TextInt => long.TryParse(Text, out long v) ? v : null;
    }

    public static Node Read(byte[] bytes)
    {
        var root = new Node("");
        int i = 0;
        ReadInto(root, bytes, ref i, 0);
        return root;
    }

    private static void ReadInto(Node parent, byte[] b, ref int i, int depth)
    {
        if (depth > 32) throw new InvalidDataException("KeyValues nested too deep");
        while (i < b.Length)
        {
            byte type = b[i++];
            if (type is 8 or 11) return; // end of this node
            string name = CString(b, ref i);
            switch (type)
            {
                case 0:
                    var child = new Node(name);
                    ReadInto(child, b, ref i, depth + 1);
                    parent.Children.Add(child);
                    break;
                case 1: parent.Children.Add(new Node(name) { Text = CString(b, ref i) }); break;
                case 2: case 6: Need(b, i, 4); parent.Children.Add(new Node(name) { Int = BitConverter.ToInt32(b, i) }); i += 4; break;
                case 3: Need(b, i, 4); parent.Children.Add(new Node(name) { Text = BitConverter.ToSingle(b, i).ToString(System.Globalization.CultureInfo.InvariantCulture) }); i += 4; break;
                case 7: case 10: Need(b, i, 8); parent.Children.Add(new Node(name) { Int = BitConverter.ToInt64(b, i) }); i += 8; break;
                default: throw new InvalidDataException($"KeyValues type {type}");
            }
        }
    }

    private static void Need(byte[] b, int i, int n)
    {
        if (i + n > b.Length) throw new InvalidDataException("KeyValues cut short");
    }

    private static string CString(byte[] b, ref int i)
    {
        int end = Array.IndexOf(b, (byte)0, i);
        if (end < 0) throw new InvalidDataException("KeyValues string not ended");
        string s = Encoding.UTF8.GetString(b, i, end - i);
        i = end + 1;
        return s;
    }
}

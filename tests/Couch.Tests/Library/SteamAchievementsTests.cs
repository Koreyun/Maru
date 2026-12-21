using System.Text;
using Couch.Library.Games;

namespace Couch.Tests.Library;

public class SteamAchievementsTests : IDisposable
{
    private readonly string _steam = Path.Combine(Path.GetTempPath(), "maru-ach-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_steam, true); } catch (DirectoryNotFoundException) { } }

    // ---- a small writer for Valve's binary KeyValues, shaped like Steam's appcache\stats files ----

    private sealed class Kv
    {
        private readonly MemoryStream _m = new();
        private void Name(byte type, string n) { _m.WriteByte(type); var b = Encoding.UTF8.GetBytes(n); _m.Write(b); _m.WriteByte(0); }
        public Kv Open(string n) { Name(0, n); return this; }
        public Kv Close() { _m.WriteByte(8); return this; }
        public Kv Str(string n, string v) { Name(1, n); var b = Encoding.UTF8.GetBytes(v); _m.Write(b); _m.WriteByte(0); return this; }
        public Kv Int(string n, int v) { Name(2, n); _m.Write(BitConverter.GetBytes(v)); return this; }
        public byte[] Bytes() { _m.WriteByte(8); return _m.ToArray(); }
    }

    private static Kv Bit(Kv k, int bit, string id, string name, string desc, bool hidden) =>
        k.Open(bit.ToString()).Str("name", id).Open("display").Open("name").Str("english", name).Close()
         .Open("desc").Str("english", desc).Close().Int("hidden", hidden ? 1 : 0).Close().Close();

    private void Write(string appId, int data, (int Bit, int Time)[] times, string account = "357139743")
    {
        var schema = new Kv().Open(appId).Open("stats").Open("1").Str("type", "ACHIEVEMENTS").Open("bits");
        Bit(schema, 0, "A0", "First steps", "Finish the tutorial", false);
        Bit(schema, 1, "A1", "Speed demon", "Win a race", false);
        Bit(schema, 2, "A2", "Secret ending", "Spoiler", true);
        Bit(schema, 3, "A3", "Collector", "Find every car", false);
        schema.Close().Close().Close().Str("gamename", "Test").Close();
        var user = new Kv().Open("cache").Int("crc", 1).Open("1").Int("data", data).Open("AchievementTimes");
        foreach (var (bit, time) in times) user.Int(bit.ToString(), time);
        user.Close().Close().Close();
        string dir = Path.Combine(_steam, "appcache", "stats");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, $"UserGameStatsSchema_{appId}.bin"), schema.Bytes());
        File.WriteAllBytes(Path.Combine(dir, $"UserGameStats_{account}_{appId}.bin"), user.Bytes());
    }

    [Fact]
    public void Counts_the_latest_unlocked_and_what_is_left_without_spoilers()
    {
        Write("244210", data: 0b0011, times: [(0, 1763000000), (1, 1763500000)]);
        var s = SteamAchievements.Read(_steam, "244210")!;
        Assert.Equal(2, s.Unlocked);
        Assert.Equal(4, s.Total);
        Assert.Equal(0.5, s.Fraction);
        Assert.Equal(["Speed demon", "First steps"], s.Latest.Select(a => a.Name));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1763500000).UtcDateTime, s.Latest[0].UnlockedUtc);
        Assert.Equal(["Collector"], s.Next.Select(a => a.Name)); // the hidden one is counted, never named
    }

    [Fact]
    public void A_hidden_achievement_once_unlocked_is_named()
    {
        Write("244210", data: 0b0100, times: [(2, 1763000000)]);
        var s = SteamAchievements.Read(_steam, "244210")!;
        Assert.Equal("Secret ending", Assert.Single(s.Latest).Name);
    }

    [Fact]
    public void No_files_or_a_broken_file_means_nothing_to_show()
    {
        Assert.Null(SteamAchievements.Read(_steam, "244210"));
        Write("244210", 0, []);
        File.WriteAllBytes(Path.Combine(_steam, "appcache", "stats", "UserGameStatsSchema_244210.bin"), [0, 65, 66]); // cut short
        Assert.Null(SteamAchievements.Read(_steam, "244210"));
        Assert.Null(SteamAchievements.Read(_steam, "../evil"));
    }

    [Fact]
    public void The_rarest_of_yours_comes_from_the_public_percentages()
    {
        Write("244210", data: 0b0011, times: [(0, 1763000000), (1, 1763500000)]);
        var s = SteamAchievements.Read(_steam, "244210")!;
        var pct = SteamAchievementRarity.Parse("""{"achievementpercentages":{"achievements":[{"name":"A0","percent":"88.5"},{"name":"A1","percent":3.1},{"name":"A3","percent":"0.4"}]}}""");
        var rare = SteamAchievementRarity.Rarest(s, pct)!.Value;
        Assert.Equal("Speed demon", rare.Achievement.Name); // A3 is rarer, but not yours
        Assert.Equal(3.1, rare.Percent, 3);
        Assert.Null(SteamAchievementRarity.Rarest(s, new Dictionary<string, double>()));
        Assert.Equal("Speed demon · 3.1% of players have it", Couch.Shell.Pages.Games.GameNews.RarestLine(rare.Achievement, 3.1));
    }
}

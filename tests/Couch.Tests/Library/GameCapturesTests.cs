using Couch.Library.Games;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Library;

public class GameCapturesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maru-captures-" + Guid.NewGuid().ToString("N"));
    private string SteamDir => Path.Combine(_root, "Steam");
    private string Videos => Path.Combine(_root, "Videos");

    public void Dispose() { try { Directory.Delete(_root, true); } catch (DirectoryNotFoundException) { } }

    private string Put(string path, int minutesAgo)
    {
        string full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, [1]);
        File.SetLastWriteTimeUtc(full, new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc).AddMinutes(-minutesAgo));
        return full;
    }

    [Fact]
    public void Steam_game_bar_and_nvidia_pictures_newest_first()
    {
        string steam1 = Put(@"Steam\userdata\357139743\760\remote\244210\screenshots\20261114_1.jpg", 60);
        Put(@"Steam\userdata\357139743\760\remote\244210\screenshots\thumbnails\20261114_1.jpg", 1); // thumbnails are not shots
        Put(@"Steam\userdata\357139743\760\remote\999\screenshots\other.jpg", 5);                 // another game
        string bar = Put(@"Videos\Captures\Assetto Corsa Launcher 2026-11-14 12_38_18 AM.png", 30);
        Put(@"Videos\Captures\Assetto Corsa Competizione 2026-11-14 01_00_00 AM.png", 2);           // "Competizione" is its own game... and a launcher-like suffix
        Put(@"Videos\Captures\Clip 2026-11-14 01_00_00 AM.mp4", 3);                                  // not a picture
        string nv = Put(@"Videos\AssettoCorsa\Highlights\shot.png", 10);

        var shots = GameCaptures.Find(Steam("244210", "Assetto Corsa"), new CaptureFolders(SteamDir, Videos));
        Assert.Contains(steam1, shots);
        Assert.Contains(bar, shots);
        Assert.Contains(nv, shots);
        Assert.DoesNotContain(shots, s => s.Contains("thumbnails") || s.Contains("other.jpg") || s.EndsWith(".mp4"));
        Assert.Equal([nv, bar, steam1], shots.Where(s => !s.Contains("Competizione")));
    }

    [Fact]
    public void All_games_in_one_walk_find_what_each_game_alone_finds()
    {
        Put(@"Steam\userdata\357139743\760\remote\244210\screenshots\20261114_1.jpg", 60);
        Put(@"Videos\Captures\Assetto Corsa Launcher 2026-11-14 12_38_18 AM.png", 30);
        Put(@"Videos\Captures\Hades 2026-11-14 12_38_18 AM.png", 20);
        Put(@"Videos\AssettoCorsa\Highlights\shot.png", 10);
        Put(@"Videos\Hades\run.jpg", 5);
        var where = new CaptureFolders(SteamDir, Videos);
        var games = new[] { Steam("244210", "Assetto Corsa"), Steam("1145360", "Hades"), Steam("1", "Celeste") };
        var all = GameCaptures.FindTakenAll(games, where);
        foreach (var g in games)
            Assert.Equal(GameCaptures.FindTaken(g, where).Select(x => x.Path), all.Where(x => x.Game == g).Select(x => x.Path));
        Assert.Equal(5, all.Count);
    }

    [Theory]
    [InlineData("Assetto Corsa 2026-11-14 12_38_18 AM", "Assetto Corsa", true)]
    [InlineData("Assetto Corsa Launcher 2026-11-14 12_38_18 AM", "Assetto Corsa", true)]
    [InlineData("Marvel Rivals 2026-11-14 12_38_18 AM", "Marvel Rivals", true)]
    [InlineData("Discord 2026-11-14 12_38_18 AM", "Assetto Corsa", false)]
    [InlineData("REANIMAL 2026-11-14 12_38_18 AM", "Reanimal", true)]
    public void A_game_bar_file_is_matched_by_its_window_title(string stem, string game, bool match) =>
        Assert.Equal(match, GameCaptures.GameBarFileIsFor(stem, game));

    [Fact]
    public void Nothing_there_finds_nothing() =>
        Assert.Empty(GameCaptures.Find(Steam("244210", "Assetto Corsa"), new CaptureFolders(SteamDir, Videos)));
}

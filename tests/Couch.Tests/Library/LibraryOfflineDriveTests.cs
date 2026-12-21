using Couch.Library;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Tests.Library;

/// <summary>
/// Bug hunt item B: a drive asleep or unplugged must never mark its games "no longer installed".
/// The scan could not look, which is not the same as the game being gone.
/// </summary>
public class LibraryOfflineDriveTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

    private static Game Folder(string dir) => new()
    {
        Id = Game.MakeId(GameStore.Folder, dir.ToLowerInvariant()), Store = GameStore.Folder, StoreId = dir,
        Name = Path.GetFileName(dir), InstallDirectory = dir, Installed = true,
        Launch = new LaunchTarget(Executable: dir + @"\game.exe"),
    };

    private static Game Steam(string id, string dir) => new()
    {
        Id = Game.MakeId(GameStore.Steam, id), Store = GameStore.Steam, StoreId = id, Name = "Game " + id,
        InstallDirectory = dir, Installed = true, Launch = new LaunchTarget(Uri: "steam://rungameid/" + id),
    };

    [Fact]
    public void A_game_folder_that_is_not_there_keeps_its_games_installed()
    {
        var files = new FakeLibraryFiles();
        files.Add(@"C:\Games\Kept\Kept.exe");
        var result = new FolderImporter(files, [@"C:\Games", @"E:\Games"]).Import();
        Assert.Contains(@"E:\Games", result.UnreachableRoots);

        var onE = Folder(@"E:\Games\Hades");
        var (changed, summary) = LibraryMerge.Apply([onE], [result], Now);

        Assert.DoesNotContain(changed, g => g.Id == onE.Id);
        Assert.Equal(0, summary.NoLongerInstalled);
        Assert.Equal(1, summary.Offline);
    }

    [Fact]
    public void A_game_folder_that_cannot_be_listed_for_a_moment_keeps_its_game_installed()
    {
        // Round two's left item (2026-12-09): access refused read as "no .exe", so the game was
        // marked not installed until the next scan.
        var files = new FakeLibraryFiles();
        files.Add(@"C:\Games\Hades\Hades.exe");
        files.Add(@"C:\Games\Gone\readme.txt");
        files.Unlistable.Add(@"C:\Games\Hades");
        var result = new FolderImporter(files, [@"C:\Games"]).Import();

        var hades = Folder(@"C:\Games\Hades");
        var gone = Folder(@"C:\Games\Gone");
        var (changed, summary) = LibraryMerge.Apply([hades, gone], [result], Now);

        Assert.DoesNotContain(changed, g => g.Id == hades.Id);
        Assert.Contains(changed, g => g.Id == gone.Id && !g.Installed); // a folder that lists with no .exe still goes
        Assert.Equal(1, summary.Offline);
        Assert.Contains(result.Problems, p => p.Contains("Hades could not be looked at", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_game_folders_unplugged_still_count_as_a_scan_so_nothing_is_removed()
    {
        var result = new FolderImporter(new FakeLibraryFiles(), [@"E:\Games"]).Import();
        Assert.True(result.StoreFound);
        var (changed, summary) = LibraryMerge.Apply([Folder(@"E:\Games\Hades")], [result], Now);
        Assert.Empty(changed);
        Assert.Equal(0, summary.NoLongerInstalled);
    }

    [Fact]
    public void A_steam_game_on_a_drive_that_cannot_be_reached_is_kept_and_one_on_a_present_drive_goes()
    {
        var onD = Steam("10", @"D:\SteamLibrary\steamapps\common\A");
        var onC = Steam("20", @"C:\Steam\steamapps\common\B");
        var scan = new ImportResult(GameStore.Steam, true, [], [], []);
        var (changed, summary) = LibraryMerge.Apply([onD, onC], [scan], Now,
            dir => !dir.StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(1, summary.NoLongerInstalled);
        Assert.Equal(1, summary.Offline);
        var gone = Assert.Single(changed);
        Assert.Equal(onC.Id, gone.Id);
        Assert.False(gone.Installed);
    }

    [Fact]
    public void When_the_drive_comes_back_the_game_is_seen_again_with_its_play_time()
    {
        var onD = Steam("10", @"D:\SteamLibrary\steamapps\common\A") with { PlayTime = TimeSpan.FromHours(3) };
        var away = LibraryMerge.Apply([onD], [new ImportResult(GameStore.Steam, true, [], [], [])], Now, _ => false);
        Assert.Empty(away.Changed);

        var back = LibraryMerge.Apply([onD], [new ImportResult(GameStore.Steam, true, [onD with { PlayTime = TimeSpan.Zero }], [], [])], Now, _ => true);
        Assert.Empty(back.Changed);
        Assert.Equal(1, back.Summary.Unchanged);
        Assert.Equal(0, back.Summary.NoLongerInstalled);
    }

    [Fact]
    public void A_reachability_check_that_throws_counts_as_unreachable()
    {
        var onD = Steam("10", @"D:\A");
        var (changed, summary) = LibraryMerge.Apply([onD], [new ImportResult(GameStore.Steam, true, [], [], [])], Now,
            _ => throw new IOException("device not ready"));
        Assert.Empty(changed);
        Assert.Equal(1, summary.Offline);
    }

    [Fact]
    public void The_log_line_names_the_games_kept_as_they_were()
    {
        Assert.Equal("0 added, 0 updated, 0 no longer installed, 3 unchanged, 2 kept as they were (their drive or share could not be reached)",
            new LibraryMergeSummary(0, 0, 0, 3, 2).ToString());
    }
}

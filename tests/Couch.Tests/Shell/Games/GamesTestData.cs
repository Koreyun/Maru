using Couch.Library;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Shell.Pages.Games;

namespace Couch.Tests.Shell.Games;

/// <summary>Games and libraries for the games screens' tests. Nothing here touches a real store or launches anything.</summary>
internal static class GamesTestData
{
    public static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

    public static Game Steam(string id, string name, DateTime? lastPlayed = null, bool hidden = false, bool favourite = false,
        bool installed = true, TimeSpan playTime = default, string? dir = null) => new()
    {
        Id = Game.MakeId(GameStore.Steam, id), Store = GameStore.Steam, StoreId = id, Name = name,
        InstallDirectory = dir ?? @"D:\Games\" + name, Launch = new LaunchTarget(Uri: "steam://rungameid/" + id),
        LastPlayedUtc = lastPlayed, Hidden = hidden, Favourite = favourite, Installed = installed, PlayTime = playTime,
        AddedUtc = Now.AddDays(-30),
    };

    public static GameLibraryState State(params Game[] games) => State(null, games);

    public static GameLibraryState State(Func<CancellationToken, LibraryScanResult>? scan, params Game[] games)
    {
        var state = new GameLibraryState(new InMemoryGameLibrary(games), scan, () => Now, Serilog.Core.Logger.None);
        state.Reload();
        return state;
    }

    public static LibraryScanResult ScanOf(params Game[] games) => new([new ImportResult(GameStore.Steam, true, games, [], [])]);
}

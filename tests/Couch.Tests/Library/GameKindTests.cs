using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Tests.Library;

/// <summary>
/// Apps that are not games (Wallpaper Engine, Lossless Scaling) stay out of Home, Continue
/// playing, search and the default grid; real games never do; and "Show in the library" on an
/// app is saved and survives a scan.
/// </summary>
public sealed class GameKindTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Game Steam(string id, string name, params string[] genres) => new()
    {
        Id = Game.MakeId(GameStore.Steam, id), Store = GameStore.Steam, StoreId = id, Name = name,
        Launch = new LaunchTarget(Uri: "steam://rungameid/" + id), Genres = genres,
    };

    // Genres as this PC's appinfo.vdf names them.
    private static readonly Game WallpaperEngine = Steam("431960", "Wallpaper Engine",
        "Casual", "Indie", "Animation & Modeling", "Design & Illustration", "Photo Editing", "Utilities");
    private static readonly Game LosslessScaling = Steam("993090", "Lossless Scaling", "Utilities");
    private static readonly Game MarvelRivals = Steam("2767030", "Marvel Rivals",
        "Action", "Adventure", "Casual", "Massively Multiplayer", "Racing", "RPG", "Strategy");

    [Fact]
    public void Wallpaper_Engine_and_Lossless_Scaling_are_software_and_hidden()
    {
        Assert.True(WallpaperEngine.IsSoftware);
        Assert.True(WallpaperEngine.IsHidden);
        Assert.True(LosslessScaling.IsSoftware);
        Assert.True(LosslessScaling.IsHidden);
    }

    [Theory]
    [InlineData("Racing", "Casual")]
    [InlineData("Action", "Utilities")] // a game genre wins over a software one
    [InlineData("Casual")]
    [InlineData("Indie", "Casual")]
    public void Games_are_never_hidden_by_the_rule(params string[] genres)
    {
        var game = Steam("1", "A game", genres);
        Assert.False(game.IsSoftware);
        Assert.False(game.IsHidden);
        Assert.False(MarvelRivals.IsHidden);
        // Genres unknown (Epic, folder games): never hidden on a guess.
        Assert.False(Steam("2", "No genres").IsHidden);
    }

    [Theory]
    // Steam's own type: an Application or a Tool is software whatever its genres say (SteamVR's
    // "Simulation", a tool with no genres at all); a Game keeps its genres as they are.
    [InlineData("Application", new[] { "Simulation" }, true)]
    [InlineData("Tool", new string[0], true)]
    [InlineData("application", new[] { "Casual", "Indie" }, true)]
    [InlineData("Game", new[] { "Casual", "Indie" }, false)]
    [InlineData(null, new[] { "Racing" }, false)]
    public void A_Steam_app_or_tool_is_software_by_its_type(string? type, string[] genres, bool software)
    {
        var saved = GameKind.WithType(type, genres);
        Assert.Equal(software, GameKind.IsSoftware(saved.ToList()));
        Assert.Equal(software, Steam("1", "x", [.. saved]).IsHidden);
        // The marker is never offered as a genre to filter by.
        Assert.Contains(GameKind.AppMarker, GameKind.SoftwareGenres);
    }

    [Fact]
    public void Show_apps_and_tools_lists_them_unless_hidden_by_hand()
    {
        Assert.True(GameKind.HiddenAsApp(isSoftware: true, shownAnyway: false, showApps: false));
        Assert.False(GameKind.HiddenAsApp(isSoftware: true, shownAnyway: false, showApps: true));
        Assert.False(GameKind.HiddenAsApp(isSoftware: true, shownAnyway: true, showApps: false));
        Assert.False(GameKind.HiddenAsApp(isSoftware: false, shownAnyway: false, showApps: false));
        Assert.False(new CouchSettingsProbe().ShowAppsInLibrary);
    }

    private sealed class CouchSettingsProbe
    {
        public bool ShowAppsInLibrary => new Couch.Core.Settings.CouchSettings().ShowAppsInLibrary;
    }

    [Fact]
    public void The_person_can_show_an_app_and_hide_a_game()
    {
        Assert.False((WallpaperEngine with { ShownAnyway = true }).IsHidden);
        Assert.True((MarvelRivals with { Hidden = true }).IsHidden);
        Assert.True((WallpaperEngine with { ShownAnyway = true, Hidden = true }).IsHidden);
    }

    [Fact]
    public void Show_in_the_library_on_an_app_is_saved_and_kept_across_a_scan()
    {
        var lib = new SqliteGameLibrary(Path.Combine(_dir, "library.db"), Serilog.Core.Logger.None);
        lib.Merge([new ImportResult(GameStore.Steam, true, [WallpaperEngine, MarvelRivals], [], [])], Now);
        Assert.True(lib.Find(WallpaperEngine.Id)!.IsHidden);

        lib.SetHidden(WallpaperEngine.Id, false);
        Assert.False(lib.Find(WallpaperEngine.Id)!.IsHidden);
        Assert.True(lib.Find(WallpaperEngine.Id)!.ShownAnyway);

        // The next scan brings the same app again: the choice stays.
        lib.Merge([new ImportResult(GameStore.Steam, true, [WallpaperEngine, MarvelRivals], [], [])], Now.AddDays(1));
        Assert.False(lib.Find(WallpaperEngine.Id)!.IsHidden);

        lib.SetHidden(WallpaperEngine.Id, true);
        Assert.True(lib.Find(WallpaperEngine.Id)!.Hidden);
        Assert.False(lib.Find(WallpaperEngine.Id)!.ShownAnyway);
    }

    [Fact]
    public void A_game_shown_again_saves_what_it_always_did()
    {
        string path = Path.Combine(_dir, "library.db");
        var lib = new SqliteGameLibrary(path, Serilog.Core.Logger.None);
        lib.Merge([new ImportResult(GameStore.Steam, true, [MarvelRivals], [], [])], Now);
        lib.SetHidden(MarvelRivals.Id, true);
        lib.SetHidden(MarvelRivals.Id, false);
        var g = lib.Find(MarvelRivals.Id)!;
        Assert.False(g.Hidden);
        Assert.False(g.ShownAnyway); // 0 in the file, as an older Maru wrote it
    }
}

using Couch.Library.Games;
using Couch.Shell.Pages.Games;

namespace Couch.Tests.Performance;

/// <summary>
/// GameArt remembers art files it found for a short while:
/// a tab switch asked Windows about the same hero two or three times per tile. Runs alone: it
/// moves GameArt's clock.
/// </summary>
[Collection(PerformanceCollection.Name)]
public sealed class GameArtExistsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("maru-gameart-").FullName;
    private long _now = 1_000_000;
    private readonly Func<long> _clock = GameArt.Clock;

    public GameArtExistsTests() => GameArt.Clock = () => _now;

    public void Dispose()
    {
        GameArt.Clock = _clock;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static Game With(string? hero, string? logo = null) =>
        new() { Id = "test:" + Guid.NewGuid().ToString("N"), StoreId = "test", Name = "Test", Store = GameStore.Folder, Artwork = new GameArtwork(Hero: hero, Logo: logo) };

    [Fact]
    public void A_file_found_is_asked_about_once_while_it_is_remembered()
    {
        string hero = Path.Combine(_dir, "hero.jpg"), logo = Path.Combine(_dir, "logo.png");
        File.WriteAllBytes(hero, [1]);
        File.WriteAllBytes(logo, [1]);
        var game = With(hero, logo);

        Assert.Equal(hero, GameArt.Wide(game));
        int asks = GameArt.DiskAsks;
        // What a wide tile asks: its art, the logo over the hero, the logo again.
        Assert.Equal(hero, GameArt.Wide(game));
        Assert.Equal(logo, GameArt.WideLogo(game));
        Assert.Equal(logo, GameArt.Logo(game));
        Assert.Equal(asks + 1, GameArt.DiskAsks); // only the logo, the first time
    }

    [Fact]
    public void Art_that_arrives_shows_at_once_and_art_deleted_goes_once_the_memory_runs_out()
    {
        string hero = Path.Combine(_dir, "late.jpg");
        var game = With(hero);
        Assert.Null(GameArt.Wide(game));
        File.WriteAllBytes(hero, [1]);
        Assert.Equal(hero, GameArt.Wide(game)); // a missing file is never remembered

        File.Delete(hero);
        _now += (long)GameArt.SeenFor.TotalMilliseconds - 1;
        Assert.Equal(hero, GameArt.Wide(game)); // still remembered
        _now += 2;
        Assert.Null(GameArt.Wide(game));
    }
}

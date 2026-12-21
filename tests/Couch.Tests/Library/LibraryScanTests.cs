using Couch.Library;
using Couch.Library.Artwork;
using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Tests.Library;

public class LibraryScanTests
{
    private readonly LogLines _log = new();

    [Fact]
    public void One_store_failing_never_stops_the_others()
    {
        var steamFiles = new FakeLibraryFiles()
            .Add(@"C:\Steam\steamapps\appmanifest_431960.acf", Samples.Text(@"Steam\appmanifest_431960.acf"));
        var registry = new FakeRegistry().Set(RegistryHive.CurrentUser, SteamImporter.RegistryKey, "SteamPath", @"C:\Steam");

        var scan = LibraryScan.Run([new Broken(), new SteamImporter(steamFiles, registry)], _log.Logger);

        Assert.Equal(2, scan.Stores.Count);
        Assert.Contains("epic: import failed: disk on fire", scan.Stores[0].Problems);
        Assert.Equal("steam:431960", Assert.Single(scan.Games).Id);
        Assert.True(_log.Any("library: Steam: 1 games"));
    }

    [Fact]
    public void Every_store_can_be_switched_off()
    {
        var none = LibraryScan.Importers(new FakeLibraryFiles(), new FakeRegistry(),
            new LibraryScanOptions { ImportSteam = false, ImportEpic = false, ImportGog = false, ImportXbox = false });
        Assert.Empty(none);
        var all = LibraryScan.Importers(new FakeLibraryFiles(), new FakeRegistry(), new LibraryScanOptions());
        Assert.Equal([GameStore.Steam, GameStore.Epic, GameStore.Gog, GameStore.Xbox], all.Select(i => i.Store));
        Assert.True(all.Single(i => i.Store == GameStore.Xbox).Experimental);
    }

    [Fact]
    public async Task Local_artwork_is_added_after_the_scan()
    {
        var files = new FakeLibraryFiles()
            .Add(@"C:\Steam\steamapps\appmanifest_431960.acf", Samples.Text(@"Steam\appmanifest_431960.acf"))
            .Add(@"C:\Steam\appcache\librarycache\431960\library_600x900.jpg");
        var registry = new FakeRegistry().Set(RegistryHive.CurrentUser, SteamImporter.RegistryKey, "SteamPath", @"C:\Steam");
        var scan = LibraryScan.Run([new SteamImporter(files, registry)], _log.Logger);

        var withArt = await LibraryScan.AddLocalArtworkAsync(scan, [new SteamLocalArtwork(files, @"C:\Steam")], _log.Logger);

        Assert.Equal(@"C:\Steam\appcache\librarycache\431960\library_600x900.jpg", Assert.Single(withArt.Games).Artwork.Cover);
    }

    private sealed class Broken : IGameImporter
    {
        public GameStore Store => GameStore.Epic;
        public bool Experimental => false;
        public ImportResult Import() => throw new IOException("disk on fire");
    }
}

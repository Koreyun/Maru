using Couch.Library.Games;

namespace Couch.Tests.Library;

public sealed class SteamSizeTests
{
    private static readonly Game Hades = new()
    {
        Id = "steam:1145360", Store = GameStore.Steam, StoreId = "1145360", Name = "Hades",
        InstallDirectory = @"D:\SteamLibrary\steamapps\common\Hades",
    };

    private static FakeLibraryFiles Disk(string size) => new FakeLibraryFiles().Add(
        @"D:\SteamLibrary\steamapps\appmanifest_1145360.acf",
        "\"AppState\"\n{\n\t\"appid\"\t\t\"1145360\"\n\t\"SizeOnDisk\"\t\t\"" + size + "\"\n}\n");

    [Fact]
    public void Steam_says_how_big_its_game_is() => Assert.Equal(16106127360, SteamSize.OnDisk(Hades, Disk("16106127360")));

    [Fact]
    public void No_size_is_null_never_zero()
    {
        Assert.Null(SteamSize.OnDisk(Hades, Disk("0")));
        Assert.Null(SteamSize.OnDisk(Hades, Disk("")));
        Assert.Null(SteamSize.OnDisk(Hades, new FakeLibraryFiles()));
        Assert.Null(SteamSize.OnDisk(Hades with { Installed = false }, Disk("5")));
        Assert.Null(SteamSize.OnDisk(Hades with { Store = GameStore.Epic }, Disk("5")));
        Assert.Null(SteamSize.OnDisk(Hades with { InstallDirectory = null }, Disk("5")));
    }
}

using Couch.Core.Displays;

namespace Couch.Tests.Displays;

public class ScreenNamesTests
{
    /// <summary>A 128-byte EDID block with a monitor name descriptor (0xFC) in the given slot.</summary>
    private static byte[] Edid(string? name, int slot = 3)
    {
        var e = new byte[128];
        byte[] header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        header.CopyTo(e, 0);
        // A serial number descriptor in slot 1, so the name is not simply the first one.
        e[72 + 3] = 0xFF;
        "SERIAL123\n"u8.ToArray().CopyTo(e, 72 + 5);
        if (name is not null)
        {
            int at = 54 + 18 * slot;
            e[at + 3] = 0xFC;
            var text = System.Text.Encoding.ASCII.GetBytes(name + "\n").Concat(Enumerable.Repeat((byte)' ', 13)).Take(13).ToArray();
            text.CopyTo(e, at + 5);
        }
        return e;
    }

    [Fact]
    public void The_monitor_name_is_read_from_its_descriptor()
    {
        Assert.Equal("LG ULTRAGEAR", ScreenNames.FromEdid(Edid("LG ULTRAGEAR")));
        Assert.Equal("HISENSE", ScreenNames.FromEdid(Edid("HISENSE", slot: 2)));
    }

    [Fact]
    public void No_name_or_not_an_edid_gives_none()
    {
        Assert.Null(ScreenNames.FromEdid(Edid(null)));
        Assert.Null(ScreenNames.FromEdid(new byte[128]));
        Assert.Null(ScreenNames.FromEdid(new byte[10]));
    }

    [Theory]
    [InlineData("LG ULTRAGEAR", "LG UltraGear")]
    [InlineData("LG ULTRAGEAR+", "LG UltraGear+")]
    [InlineData("BENQ EW3270U", "BenQ EW3270U")]
    [InlineData("SAMSUNG", "Samsung")]
    [InlineData("HISENSE", "Hisense")]
    [InlineData("AOC 2590G4", "AOC 2590G4")]
    [InlineData("Dell U2720Q", "Dell U2720Q")]
    public void Names_in_capitals_are_written_as_people_write_them(string edid, string shown)
    {
        Assert.Equal(shown, ScreenNames.Tidy(edid));
    }

    [Theory]
    [InlineData("GSM5CE9", "LG screen")]
    [InlineData("HEC002F", "Hisense screen")]
    [InlineData("AOC2590", "AOC screen")]
    [InlineData("ZZZ0001", "Screen")]
    public void Without_a_name_the_maker_says_which_screen(string id, string shown)
    {
        Assert.Equal(shown, ScreenNames.Base(new ScreenFacts(id, null)));
        Assert.Equal(shown, ScreenNames.For(id, null));
    }

    [Fact]
    public void Repeated_names_are_told_apart_by_place()
    {
        var names = ScreenNames.Friendly(
        [
            new ScreenFacts("GSM5CE9", "LG ULTRAGEAR", Main: true, Left: 0),
            new ScreenFacts("GSM5CEA", "LG ULTRAGEAR", Left: -2560),
            new ScreenFacts("HEC002F", "HISENSE"),
        ]);
        Assert.Equal("LG UltraGear (main)", names["GSM5CE9"]);
        Assert.Equal("LG UltraGear (left)", names["GSM5CEA"]);
        Assert.Equal("Hisense", names["HEC002F"]);
    }

    [Fact]
    public void Repeats_with_no_place_are_numbered()
    {
        var names = ScreenNames.Friendly([new ScreenFacts("DEL0001", null), new ScreenFacts("DEL0002", null)]);
        Assert.Equal("Dell screen", names["DEL0001"]);
        Assert.Equal("Dell screen 2", names["DEL0002"]);
        Assert.Equal(2, names.Values.Distinct().Count());
    }

    [Fact]
    public void Two_placed_repeats_are_left_and_right()
    {
        var names = ScreenNames.Friendly([new ScreenFacts("AOC0001", null, Left: 2560), new ScreenFacts("AOC0002", null, Left: -1080)]);
        Assert.Equal("AOC screen (right)", names["AOC0001"]);
        Assert.Equal("AOC screen (left)", names["AOC0002"]);
    }
}

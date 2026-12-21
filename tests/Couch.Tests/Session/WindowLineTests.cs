using Couch.Core.Session;

namespace Couch.Tests.Session;

public class WindowLineTests
{
    // %LOCALAPPDATA%\CouchMode\windows.txt on 2026-11-15, front-most first.
    private static readonly string[] Real =
    [
        "2954186|3|-2|6|363|230",
        "7933818|1|356|0|1285|677",
        "2362682|1|0|0|1080|672",
        "2231976|1|0|3|853|467",
        "131968|1|0|0|853|480",
        "2559808|2|185|71|302|179",
        "10162362|2|310|130|557|347",
    ];

    [Fact]
    public void The_prototypes_windows_file_reads_back_exactly()
    {
        foreach (var line in Real)
        {
            Assert.True(WindowLine.TryParse(line, out var w));
            Assert.Equal(line, w.ToString());
        }
    }

    [Fact]
    public void A_snapped_window_keeps_where_it_stood_beside_its_place_before_the_snap()
    {
        const string line = "42|1|100|100|900|700|0|0|1287|1399";
        Assert.True(WindowLine.TryParse(line, out var w));
        Assert.Equal((0, 0, 1287, 1399), w.Snapped);
        Assert.Equal(line, w.ToString());
        Assert.False(WindowLine.TryParse("42|1|100|100|900|700|0|0", out _));

        Assert.Empty(WindowLine.Moved([line], [line]));
        Assert.Empty(WindowLine.Moved([line], ["42|1|0|0|1287|1399"]));              // put there, no longer snapped
        Assert.Equal([line], WindowLine.Moved([line], ["42|1|100|100|900|700"]));    // unsnapped: the old way
        Assert.Equal(["42|1|100|100|900|700"], WindowLine.Moved(["42|1|100|100|900|700"], [line]));
    }

    [Fact]
    public void Windows_are_put_back_from_the_back_most_forward()
    {
        var order = WindowLine.InRestoreOrder(Real).Select(w => w.Handle).ToList();
        Assert.Equal(10162362, order[0]);
        Assert.Equal(2954186, order[^1]);
    }

    [Theory]
    [InlineData(1u, 4u)] // normal -> shown without taking focus
    [InlineData(2u, 7u)] // minimized -> stays minimized, no focus
    [InlineData(3u, 3u)] // maximized -> maximized
    [InlineData(0u, 4u)]
    public void Show_state_is_kept_without_stealing_focus(uint saved, uint restore)
    {
        Assert.Equal(restore, new WindowLine(1, saved, 0, 0, 1, 1).RestoreShowCommand);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1|2|3")]
    [InlineData("abc|1|0|0|10|10")]
    [InlineData("1|1|0|0|10|10|extra")]
    public void Broken_lines_are_skipped(string line)
    {
        Assert.False(WindowLine.TryParse(line, out _));
        Assert.Empty(WindowLine.InRestoreOrder([line]));
    }

    [Fact]
    public void Windows_that_stayed_put_are_left_alone_and_minimized_counts_however_it_was_shown()
    {
        Assert.Empty(WindowLine.Moved(["1|2|0|0|10|10", "2|1|0|0|10|10"], ["1|6|0|0|10|10", "2|1|0|0|10|10"]));
        Assert.Equal(["2|1|0|0|10|10"], WindowLine.Moved(["2|1|0|0|10|10", "3|1|0|0|10|10"], ["2|2|0|0|10|10"]));
    }
}

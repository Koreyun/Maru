using Couch.Core.QuickMenu;

namespace Couch.Tests.QuickMenu;

/// <summary>
/// The sound devices read as the quick menu opens answer the Sound row's first ask only while
/// fresh (review of ec86cf9, 2026-12-09): a first ask a minute later, from the Sound view (the
/// row's value never asked because Windows had no default device), read the list from the open.
/// </summary>
public sealed class FirstReadTests
{
    [Fact]
    public void The_first_ask_at_once_gets_the_value_read_at_the_open_and_later_asks_read_again()
    {
        int reads = 0;
        var ask = FirstRead.Reuse("open", () => $"read {++reads}", () => TimeSpan.FromMilliseconds(20), FirstRead.Fresh);
        Assert.Equal("open", ask());
        Assert.Equal("read 1", ask());
        Assert.Equal("read 2", ask());
    }

    [Fact]
    public void A_first_ask_long_after_the_open_reads_again()
    {
        // A headset plugged in while the menu was open: the Sound view lists it.
        var elapsed = TimeSpan.Zero;
        var ask = FirstRead.Reuse("devices at the open", () => "devices now", () => elapsed, FirstRead.Fresh);
        elapsed = TimeSpan.FromMinutes(1);
        Assert.Equal("devices now", ask());
        Assert.Equal("devices now", ask());
    }
}

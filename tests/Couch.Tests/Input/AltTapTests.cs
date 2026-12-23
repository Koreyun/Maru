using Couch.Core.Input;

namespace Couch.Tests.Input;

/// <summary>Moving the focus (2026-12-22: YouTube took no key after the quick menu closed over it).</summary>
public class AltTapTests
{
    [Fact]
    public void Alt_is_never_tapped_alone_and_every_key_is_let_go()
    {
        Assert.Equal([((byte)0x12, false), (AltTap.Unused, false), (AltTap.Unused, true), ((byte)0x12, true)], AltTap.Keys);
    }

    [Theory]
    [InlineData(true, true, true, "ask")] // the menu closing: its own window is in front
    [InlineData(true, true, false, "ask tap ask")]
    [InlineData(true, false, true, "tap ask")] // the menu opening over an app
    [InlineData(false, true, false, "ask")] // the workaround switched off
    [InlineData(false, false, true, "ask")]
    public void It_is_tapped_only_when_it_is_needed(bool allowed, bool own, bool given, string expected)
    {
        var did = new List<string>();
        bool result = AltTap.Ask(allowed, own, () => did.Add("tap"), () => { did.Add("ask"); return given; });
        Assert.Equal(expected, string.Join(' ', did));
        Assert.Equal(given, result);
    }
}

using Couch.Core.Design;
using Couch.Core.Settings;

namespace Couch.Tests.Design;

public sealed class PictureMemoryTests
{
    [Fact]
    public void The_setting_defaults_to_512_MB_and_0_means_no_bound()
    {
        Assert.Equal(512, TestPc.Settings.ShellArtworkMemoryMb);
        Assert.Equal(512L * 1024 * 1024, PictureMemory.BytesFor(512));
        Assert.Null(PictureMemory.BytesFor(0));
        // At the TV's size: the shelf's art is one 4K picture, as on the graphics card.
        Assert.Equal(RenderBudget.FourKPictureBytes, PictureMemory.BytesOf(3840, 2160));
        // The default holds a screen and one either side (the shelf, its logo, 16 covers: about 65 MB
        // each) and nine more shelf pictures to move back to.
        long screen = PictureMemory.BytesOf(3840, 2160) + PictureMemory.BytesOf(1280, 320) + 16 * PictureMemory.BytesOf(560, 840);
        Assert.True(PictureMemory.BytesFor(PictureMemory.DefaultMb) >= 3 * screen + 9 * PictureMemory.BytesOf(3840, 2160));
    }

    [Fact]
    public void The_least_recently_used_go_first_once_past_the_bound()
    {
        var cache = new LruByBytes<string, int>(bound: 300);
        cache.Add("a", 1, 100);
        cache.Add("b", 2, 100);
        cache.Add("c", 3, 100);
        Assert.True(cache.TryGet("a", out _)); // a is now the most recent
        cache.Add("d", 4, 100);                // over 300: b, the least recent, goes
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("a", out int a));
        Assert.Equal(1, a);
        Assert.Equal(300, cache.Bytes);
        Assert.Equal(3, cache.Count);
        Assert.Equal(1, cache.Evicted);
    }

    [Fact]
    public void The_newest_is_kept_even_alone_over_the_bound_and_a_key_added_again_replaces_its_size()
    {
        var cache = new LruByBytes<string, string>(bound: 100);
        cache.Add("small", "s", 10);
        cache.Add("huge", "h", 500);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGet("huge", out _));
        cache.Add("huge", "h2", 50);
        Assert.Equal(50, cache.Bytes);
        Assert.True(cache.TryGet("huge", out string? again));
        Assert.Equal("h2", again);
    }

    [Fact]
    public void Without_a_bound_everything_is_kept()
    {
        var cache = new LruByBytes<int, int>(bound: null);
        for (int i = 0; i < 1000; i++) cache.Add(i, i, 33_177_600);
        Assert.Equal(1000, cache.Count);
        Assert.Equal(0, cache.Evicted);
    }
}

using Couch.Core.Audio.Surround;
using Couch.Core.Session;
using Couch.Core.Settings;

namespace Couch.Tests.Audio;

/// <summary>
/// "Set up surround" on any PC (2026-12-13): off by default, what is missing said in plain
/// words, the virtual device never offered as a speaker, and the front's device not offered beside the couch.
/// </summary>
public class SurroundGuideTests
{
    private static readonly AudioDevice Cable = new("{cable}", "CABLE Input (VB-Audio Virtual Cable)");
    private static readonly AudioDevice Tv = new("{tv}", "Samsung TV (NVIDIA High Definition Audio)");
    private static readonly AudioDevice Desk = new("{desk}", "Speakers (Realtek(R) Audio)");
    private static readonly AudioDevice Usb = new("{usb}", "Speakers (USB Audio Device)");

    [Fact]
    public void Surround_is_off_on_a_new_install()
    {
        Assert.False(TestPc.Settings.SurroundAuto);
        Assert.Equal("", TestPc.Settings.SurroundFront);
    }

    [Fact]
    public void Without_the_virtual_device_the_guide_says_where_to_get_it()
    {
        var s = TestPc.After(new CouchSettings { SurroundFront = "Samsung TV" });
        string? missing = SurroundGuide.Missing(s, [Tv, Desk]);
        Assert.Equal(SurroundGuide.VirtualMissing, missing);
        Assert.Contains(SurroundGuide.VirtualSource, missing);
        Assert.Contains("5.1", missing);
        Assert.Null(SurroundGuide.Virtual(s, [Tv, Desk]));
    }

    [Fact]
    public void With_the_virtual_device_the_front_is_next_then_it_is_ready()
    {
        var none = TestPc.Settings;
        Assert.StartsWith("Choose the front", SurroundGuide.Missing(none, [Cable, Tv, Desk]));
        var front = TestPc.After(new CouchSettings { SurroundFront = Tv.Name });
        Assert.Null(SurroundGuide.Missing(front, [Cable, Tv, Desk]));
        Assert.StartsWith("Ready", SurroundGuide.Next(front, [Cable, Tv, Desk]));
        Assert.StartsWith("Surround is on", SurroundGuide.Next(TestPc.After(new CouchSettings { SurroundFront = Tv.Name, SurroundAuto = true }), [Cable, Tv, Desk]));
    }

    [Fact]
    public void A_TV_that_is_not_a_screen_now_still_counts_and_says_so()
    {
        // A TV's own sound device only exists while the TV is a screen.
        var s = TestPc.After(new CouchSettings { SurroundFront = "Samsung TV" });
        Assert.Null(SurroundGuide.Missing(s, [Cable, Desk]));
        Assert.Equal("Samsung TV, not connected now", SurroundGuide.Describe(s, [Cable, Desk], SurroundRole.Front));
    }

    [Fact]
    public void The_virtual_device_and_devices_already_used_are_not_offered()
    {
        var s = TestPc.After(new CouchSettings { SurroundFront = Tv.Name, SurroundLeft = "USB Audio" });
        Assert.Equal([Desk, Usb], SurroundGuide.Choices(s, [Cable, Tv, Desk, Usb], SurroundRole.Right)); // one pair can play both sides
        Assert.Equal([Tv, Desk], SurroundGuide.Choices(s, [Cable, Tv, Desk, Usb], SurroundRole.Front));
        Assert.Equal([Desk, Usb], SurroundGuide.Choices(s, [Cable, Tv, Desk, Usb], SurroundRole.Left));
    }

    [Fact]
    public void Empty_surrounds_play_from_the_front()
    {
        var s = TestPc.Settings;
        Assert.Equal(SurroundGuide.FromTheFront, SurroundGuide.Describe(s, [Cable], SurroundRole.Left));
        Assert.Equal("Not set", SurroundGuide.Describe(s, [Cable], SurroundRole.Front));
        Assert.Equal(nameof(CouchSettings.SurroundRight), SurroundGuide.SettingFor(SurroundRole.Right));
    }

    [Fact]
    public void Surround_settings_leave_the_group_lists_for_their_own_page()
    {
        foreach (var d in SettingsCatalog.All)
            Assert.Equal(d.Name.StartsWith("Surround", StringComparison.Ordinal) && d.Name != nameof(CouchSettings.SurroundAuto), d.OnSurroundPage);
        Assert.False(SettingsCatalog.Get(nameof(CouchSettings.SurroundAuto)).OnSurroundPage);
    }
}

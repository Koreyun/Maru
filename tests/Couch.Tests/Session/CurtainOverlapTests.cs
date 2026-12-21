using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

/// <summary>
/// CurtainOverlapsEnter (the Ondol to Maru hand-off, 2026-11-19): the desk is remembered while
/// the loading screen's process starts, and the screens change only once it is on screen.
/// </summary>
public class CurtainOverlapTests : SessionTestBase
{
    private int At(string line) => W.Journal.FindIndex(l => l.StartsWith(line, StringComparison.Ordinal));

    [Fact]
    public void The_desk_is_remembered_while_the_loading_screen_opens_and_the_screens_wait_for_it()
    {
        HaveTvSnapshotFromThisBoot();
        W.Curtain.Split = true;
        W.Session().Enter();

        int begin = At("hw: curtain begin"), windows = At("windows: remembered"), shown = At("hw: curtain shown");
        int screens = W.Journal.FindIndex(l => l.StartsWith("hw: restore") || l.StartsWith("hw: steps"));
        Assert.True(begin >= 0 && windows > begin, "the windows are remembered after the loading screen was asked for");
        Assert.True(shown > windows, "the wait for the loading screen comes after the desk is remembered");
        Assert.True(screens > shown, "the screens change only under the loading screen");
        Assert.Contains(W.LogLines(), l => l.StartsWith("couch: timings:") && l.Contains("(CurtainOverlapsEnter)"));
        Assert.Equal("tv", W.Displays.Arrangement);
    }

    [Fact]
    public void Off_it_waits_for_the_loading_screen_first_as_before()
    {
        var w = new FakeWorld(TestPc.After(new CouchSettings { CurtainOverlapsEnter = false }));
        w.Curtain.Split = true;
        w.Files.Binary[w.Paths.TvSnapshot] = System.Text.Encoding.ASCII.GetBytes("tv".PadRight(208));
        w.Files.Files[w.Paths.TvSnapshotBoot] = w.Clock.BootTimeUtc.Ticks.ToString();
        w.Session().Enter();

        int show = w.Journal.FindIndex(l => l.StartsWith("hw: curtain show"));
        int windows = w.Journal.FindIndex(l => l.StartsWith("windows: remembered"));
        Assert.True(show >= 0 && windows > show);
        Assert.DoesNotContain(w.Journal, l => l.StartsWith("hw: curtain begin"));
    }

    [Fact]
    public void The_shell_loads_while_the_screens_switch_and_shows_once_they_have()
    {
        HaveTvSnapshotFromThisBoot();
        W.Frontend.Holdable = true;
        W.Frontend.Open = false;
        W.Session().Enter();

        var hw = W.Hardware();
        int held = hw.IndexOf("frontend start held"), ready = hw.IndexOf("frontend screens ready");
        int screens = hw.FindIndex(l => l.StartsWith("restore") || l.StartsWith("steps"));
        Assert.True(held >= 0 && screens > held, "started before the screens switch");
        Assert.True(ready > screens, "told only after the screens switched");
        Assert.DoesNotContain("frontend start", hw); // not started a second time
        Assert.Equal(1, W.Frontend.Starts);
    }

    [Fact]
    public void A_failed_switch_closes_the_held_shell_again()
    {
        HaveTvSnapshotFromThisBoot();
        W.Frontend.Holdable = true;
        W.Frontend.Open = false;
        var session = W.Session();
        session.CrashTestStep = "Displays";
        Assert.ThrowsAny<Exception>(() => session.Enter());
        Assert.Contains("frontend close", W.Hardware());
        Assert.False(W.Frontend.Open);
    }

    [Fact]
    public void Off_the_shell_starts_after_the_switch_as_before()
    {
        var w = new FakeWorld(TestPc.After(new CouchSettings { ShellStartsDuringSwitch = false }));
        w.Files.Binary[w.Paths.TvSnapshot] = System.Text.Encoding.ASCII.GetBytes("tv".PadRight(208));
        w.Files.Files[w.Paths.TvSnapshotBoot] = w.Clock.BootTimeUtc.Ticks.ToString();
        w.Frontend.Holdable = true;
        w.Frontend.Open = false;
        w.Session().Enter();
        Assert.DoesNotContain("frontend start held", w.Hardware());
        Assert.Contains("frontend start", w.Hardware());
    }
}

using Couch.Core.Desktop;
using Couch.Core.Session;
using Couch.Core.Settings;

namespace Couch.Tests.Session;

/// <summary>The desktop's icons and the pointer after couch mode (RestoreIconsAndPointer), the question on a new TV (AskOnNewTv), and the longer wait (TvWaitSeconds).</summary>
public class DeskComfortTests : SessionTestBase
{
    private sealed class Answer(Func<bool> pressed) : IPictureAnswer { public bool Pressed() => pressed(); }

    public DeskComfortTests() => HaveTvSnapshotFromThisBoot();

    private void Set(string name, object value) => W.Settings = SettingsCatalog.With(W.Settings, name, value);

    private void HaveIcons() { W.Icons.Places["bin"] = (10, 10); W.Icons.Places["game"] = (2000, 400); }

    // ---- icons and pointer ----

    [Fact]
    public void Icons_and_pointer_come_back_where_they_were()
    {
        HaveIcons();
        W.Desktop.Pointer = (1234, -56);
        var s = W.Session();
        Assert.True(s.Enter());
        W.Icons.Places["game"] = (10, 90);
        s.Leave(true);
        Assert.Equal((2000, 400), W.Icons.Places["game"]);
        Assert.Contains("pointer 1234,-56", W.Hardware());
        Assert.DoesNotContain("center cursor", W.Hardware());
        Assert.Equal("", State.SavedPointer);
        Assert.Contains("place 1 icons", W.Hardware()); // only the one that moved
    }

    [Fact]
    public void Icons_Explorer_moves_again_are_put_back_again()
    {
        HaveIcons();
        W.Icons.AfterPlace = n => { if (n == 1) W.Icons.Places["bin"] = (99, 99); };
        var s = W.Session();
        s.Enter();
        W.Icons.Places["game"] = (10, 90);
        s.Leave(true);
        Assert.Equal((10, 10), W.Icons.Places["bin"]);
    }

    [Fact]
    public void Icons_that_are_gone_or_new_are_left_alone()
    {
        HaveIcons();
        var s = W.Session();
        s.Enter();
        W.Icons.Places.Remove("game");
        W.Icons.Places["new"] = (7, 7);
        s.Leave(true);
        Assert.False(W.Icons.Places.ContainsKey("game"));
        Assert.Equal((7, 7), W.Icons.Places["new"]);
    }

    [Fact]
    public void Auto_arranged_icons_are_never_touched()
    {
        HaveIcons();
        W.Icons.Arranged = true;
        var s = W.Session();
        s.Enter();
        W.Icons.Places["game"] = (10, 90);
        s.Leave(true);
        Assert.DoesNotContain(W.Hardware(), l => l.StartsWith("place"));
    }

    [Fact]
    public void Off_the_icons_are_left_and_the_pointer_goes_to_the_middle()
    {
        Set(nameof(CouchSettings.RestoreIconsAndPointer), false);
        HaveIcons();
        W.Desktop.Pointer = (5, 5);
        var s = W.Session();
        s.Enter();
        W.Icons.Places["game"] = (10, 90);
        s.Leave(true);
        Assert.Equal((10, 90), W.Icons.Places["game"]);
        Assert.Contains("center cursor", W.Hardware());
    }

    [Fact]
    public void A_pointer_spot_no_screen_shows_any_more_means_the_middle()
    {
        W.Desktop.Pointer = (-900, 5);
        W.Desktop.PointerSpotGone = true;
        var s = W.Session();
        s.Enter();
        s.Leave(true);
        Assert.Contains("center cursor", W.Hardware());
    }

    [Fact]
    public void A_desktop_that_cannot_be_read_stops_nothing()
    {
        W.Icons.Throws = true;
        var s = W.Session();
        Assert.True(s.Enter());
        s.Leave(true);
        Assert.False(State.Couch);
        Assert.Equal("desk", W.Displays.Arrangement);
    }

    // ---- "Can you see this?" ----

    [Fact]
    public void An_answer_keeps_the_TV_and_it_is_not_asked_again()
    {
        int polls = 0;
        W.Answer = new Answer(() => ++polls > 5);
        var s = W.Session();
        Assert.True(s.Enter());
        Assert.Contains(W.Hardware(), l => l.StartsWith("curtain ask " + PictureCheck.Question));
        s.Leave(true);
        W.Journal.Clear();
        W.Answer = new Answer(() => throw new InvalidOperationException("asked again"));
        Assert.True(W.Session().Enter());
        Assert.DoesNotContain(W.Hardware(), l => l.StartsWith("curtain ask"));
    }

    [Fact]
    public void Without_an_answer_the_desk_comes_back_by_itself_and_it_asks_again_next_time()
    {
        W.Answer = new Answer(() => false);
        var s = W.Session();
        int told = 0;
        s.NobodyAnswered += () => told++;
        Assert.False(s.Enter());
        Assert.False(State.Couch);
        Assert.False(State.Entering);
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.Equal(0, W.Frontend.Starts - W.Frontend.Closes);
        Assert.Equal(1, told);
        Assert.False(s.EnterWaits);
        W.Journal.Clear();
        Assert.False(s.Enter());
        Assert.Contains(W.Hardware(), l => l.StartsWith("curtain ask"));
    }

    [Fact]
    public void A_button_already_held_is_not_an_answer()
    {
        W.Answer = new Answer(() => true);
        Assert.False(W.Session().Enter());
    }

    [Fact]
    public void The_seconds_left_are_said_once_each()
    {
        W.Answer = new Answer(() => false);
        W.Session().Enter();
        var asks = W.Hardware().Where(l => l.StartsWith("curtain ask")).ToList();
        Assert.Equal((int)PictureCheck.Wait.TotalSeconds, asks.Count);
        Assert.Equal(asks.Count, asks.Distinct().Count());
    }

    [Fact]
    public void Asking_for_the_desk_ends_the_question()
    {
        CouchSession? s = null;
        W.Answer = new Answer(() => { Assert.True(s!.EnterWaits); s.StopEntering(); return false; });
        s = W.Session();
        var before = W.Clock.UtcNow;
        Assert.False(s.Enter());
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.Single(W.Hardware(), l => l.StartsWith("curtain ask"));
    }

    [Fact]
    public void A_PC_that_used_couch_mode_before_is_not_asked()
    {
        var state = State;
        state.CouchSinceTicks = W.Clock.UtcNow.AddDays(-3).Ticks;
        W.State.Save(state);
        W.Answer = new Answer(() => false);
        Assert.True(W.Session().Enter());
        Assert.DoesNotContain(W.Hardware(), l => l.StartsWith("curtain ask"));
        Assert.Contains("HEC002F", W.Files.Files[W.Paths.TvsSeen]);
    }

    [Fact]
    public void Switched_off_it_never_asks()
    {
        Set(nameof(CouchSettings.AskOnNewTv), false);
        W.Answer = new Answer(() => false);
        Assert.True(W.Session().Enter());
    }

    // ---- a slow TV ----

    /// <summary>The TV cannot be switched to until this long after the start.</summary>
    private void TvComesAfter(double seconds)
    {
        var from = W.Clock.UtcNow;
        W.Displays.ApplyRestores = false;
        W.Clock.OnSleep = now => { if ((now - from).TotalSeconds >= seconds) { W.Displays.ApplyRestores = true; StepsWork(); } };
    }

    [Fact]
    public void A_projector_that_needs_a_minute_is_waited_for()
    {
        Set(nameof(CouchSettings.TvWaitSeconds), 90);
        TvComesAfter(60);
        Assert.True(W.Session().Enter());
        Assert.Equal("tv", W.Displays.Arrangement);
        Assert.Contains("curtain ask Waiting for the TV|", W.Hardware());
        Assert.Contains(W.LogLines(), l => l.Contains("TvWaitSeconds"));
    }

    [Fact]
    public void Without_the_setting_the_desk_comes_back_as_before()
    {
        TvComesAfter(60);
        var before = W.Clock.UtcNow;
        Assert.False(W.Session().Enter());
        Assert.False(State.Couch);
        Assert.DoesNotContain(W.LogLines(), l => l.Contains("TvWaitSeconds"));
    }

    [Fact]
    public void Asking_for_the_desk_ends_the_wait()
    {
        Set(nameof(CouchSettings.TvWaitSeconds), 120);
        W.Displays.ApplyRestores = false;
        var s = W.Session();
        var from = W.Clock.UtcNow;
        DateTime? asked = null;
        W.Clock.OnSleep = now => { if (asked is null && s.EnterWaits) { asked = now; Assert.True(s.StopEntering()); } };
        Assert.False(s.Enter());
        Assert.NotNull(asked);
        Assert.InRange((W.Clock.UtcNow - asked!.Value).TotalSeconds, 0, 60);
        Assert.False(s.StopEntering()); // nothing is being entered any more
    }
}

using Couch.Core.Audio;
using Couch.Core.Install;
using Couch.Core.Power;
using Couch.Core.Remote;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tests.Tv;
using Couch.Tv.Adb;

namespace Couch.Tests.Session;

/// <summary>Round 5 of the bug hunt (2026-12-17): the sleep timer, the desk's screens, the TV's volume and adb, the phone remote.</summary>
public sealed class HuntRoundFiveTests : SessionTestBase
{
    private static readonly DateTime T0 = new(2026, 12, 17, 22, 0, 0, DateTimeKind.Utc);
    private readonly List<string> _log = [];

    private static PlayingNow Film(string path, int minutesLeft) => new(path, path, TimeSpan.FromMinutes(minutesLeft));

    // ---- the sleep timer ----

    [Fact]
    public void A_minutes_timer_set_after_a_film_broke_off_is_not_taken_over_by_the_next_film()
    {
        var timer = new SleepTimer(ListSink.Logger(_log));
        timer.StartAtEnd(Film("a", 40));
        Assert.True(timer.FilmFailed(T0));
        timer.Cancel("the person");
        timer.StartMinutes(30, T0);
        Assert.False(timer.Tick(T0.AddMinutes(1), Film("b", 100)).Fire);
        Assert.True(timer.Tick(T0.AddMinutes(30), Film("b", 71)).Fire);
    }

    [Fact]
    public void The_film_followed_again_after_a_failure_still_ends_the_evening()
    {
        var timer = new SleepTimer(ListSink.Logger(_log));
        timer.StartAtEnd(Film("a", 40));
        Assert.True(timer.FilmFailed(T0));
        timer.Tick(T0.AddMinutes(1), Film("a", 40));
        timer.Tick(T0.AddMinutes(40), Film("a", 1));
        Assert.True(timer.Tick(T0.AddMinutes(41), Film("b", 40)).Fire); // on to the next film: that was the end
    }

    // ---- the desk's screens ----

    [Fact]
    public void A_desk_screen_that_was_off_before_the_sofa_is_not_waited_for_on_the_way_back()
    {
        W.Displays.Arrangement = "desk-aoc-off";
        HaveTvSnapshotFromThisBoot();
        var switcher = W.Session().Displays;
        switcher.SetCouchDisplay(new CouchState());
        Assert.Equal("tv", W.Displays.Arrangement);
        var before = W.Clock.UtcNow;

        switcher.RestoreDeskDisplay(new CouchState());

        Assert.Equal("desk-aoc-off", W.Displays.Arrangement);
        Assert.True(W.Clock.UtcNow - before < TimeSpan.FromSeconds(1), $"waited {W.Clock.UtcNow - before}");
        Assert.DoesNotContain(W.LogLines(), l => l.Contains("falling back"));
    }

    // ---- the TV ----

    [Fact]
    public void The_tvs_volume_answers_after_the_pcs_clock_is_set_back()
    {
        var t = new TvVolumeThrottle();
        Assert.NotNull(t.Press(TvVolumeKey.Up, T0));
        Assert.NotNull(t.Press(TvVolumeKey.Up, T0.AddHours(-1)));

        Assert.Null(t.Press(TvVolumeKey.Up, T0.AddHours(-1).AddMilliseconds(10))); // waits
        Assert.Null(t.Press(TvVolumeKey.Up, T0.AddHours(-2)));
        Assert.Equal(T0.AddHours(-2) + t.Interval, t.DueAt); // not in an hour
    }

    [Fact]
    public async Task A_volume_press_does_not_wait_for_the_wake_with_the_builtin_client_either()
    {
        const string key = @"C:\Users\test\AppData\Local\Maru\adbkey";
        W.Files.Files[key] = AdbProtocolTests.TestKey.ExportPkcs8PrivateKeyPem();
        W.Files.Files[key + ".pub"] = AdbProtocolTests.TestPublicKey;
        using var wake = new ManualResetEventSlim(false);
        int asked = 0;
        var pressed = new TaskCompletionSource();
        var connector = new FakeConnector(() =>
        {
            if (Interlocked.Increment(ref asked) == 1) wake.Wait(TimeSpan.FromSeconds(30));
            else pressed.TrySetResult();
            return new FakeAdbDevice { TrustedKeys = { AdbProtocolTests.TestKey } };
        });
        IAdbTransport native = new AdbNative(new AdbKeyStore(W.Files, key, readOnly: false, "couch@test", W.Log), connector, W.Log);

        native.ShellInBackground("192.168.1.50:5555", "wake");
        SpinWait.SpinUntil(() => Volatile.Read(ref asked) == 1, TimeSpan.FromSeconds(10));
        native.ShellNow("192.168.1.50:5555", "volume");

        Assert.Same(pressed.Task, await Task.WhenAny(pressed.Task, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.False(wake.IsSet);
        wake.Set();
        Assert.True(native.WaitIdle(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Another_device_that_has_not_allowed_this_pc_is_not_the_tv()
    {
        var adb = new AndroidTvTests.FakeAdb();
        adb.Replies["devices"] = "List of devices attached\nR5CT1234\tunauthorized\n192.168.1.50:5555\tdevice";
        Assert.Equal(AdbConnectState.Connected, new AdbExeTransport(adb, TimeSpan.Zero).Connect("192.168.1.50:5555", TimeSpan.Zero).State);
        adb.Replies["devices"] = "List of devices attached\nR5CT1234\tdevice\n192.168.1.50:5555\tunauthorized";
        Assert.Equal(AdbConnectState.Unauthorized, new AdbExeTransport(adb, TimeSpan.Zero).Connect("192.168.1.50:5555", TimeSpan.Zero).State);
        // Newer adb says so on connect, and the TV may then be missing from the list: it is asking, not unreachable.
        adb.Replies["connect"] = "failed to authenticate to 192.168.1.50:5555";
        adb.Replies["devices"] = "List of devices attached\n";
        Assert.Equal(AdbConnectState.Unauthorized, new AdbExeTransport(adb, TimeSpan.Zero).Connect("192.168.1.50:5555", TimeSpan.Zero).State);
    }

    // ---- the phone remote ----

    [Fact]
    public void Enter_on_the_phones_keyboard_types_the_text_and_presses_no_button()
    {
        // Enter clicks a form's first submit button, and a button with no type is one (Erase stood before Type).
        var buttons = System.Text.RegularExpressions.Regex.Matches(RemotePage.Remote("#AABBCC"), "<button[^>]*>").Select(m => m.Value).ToList();
        Assert.All(buttons.Where(b => b.Contains("data-b=")), b => Assert.Contains("type=\"button\"", b));
        Assert.Single(buttons, b => b.Contains("type=\"submit\""));
    }

    [Fact]
    public void The_pairing_page_names_the_settings_group_as_settings_does() =>
        Assert.Contains("Settings, " + SettingsCatalog.GroupLabel(SettingGroup.ControllersAndRemote) + ", " + SettingSections.Get("PhoneRemote").Title + ", Pair a phone", RemotePage.PairHelp);
}

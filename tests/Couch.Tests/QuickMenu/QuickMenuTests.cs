using Couch.Core.Input;
using Couch.Core.QuickMenu;
using Couch.Tests.Fakes;

namespace Couch.Tests.QuickMenu;

public sealed class FakeVolume : ISystemVolume
{
    public VolumeLevel? Level { get; set; } = new VolumeLevel(0.40f, false);
    public List<string> Calls { get; } = [];
    public bool Fail { get; set; }

    public VolumeLevel? Read() => Level;

    public void SetLevel(float scalar)
    {
        if (Fail) throw new InvalidOperationException("device gone");
        Calls.Add($"level {scalar:0.00}");
        Level = Level!.Value with { Scalar = scalar };
    }

    public void SetMuted(bool muted)
    {
        if (Fail) throw new InvalidOperationException("device gone");
        Calls.Add(muted ? "mute" : "unmute");
        Level = Level!.Value with { Muted = muted };
    }
}

public sealed class FakeGame : IRunningGame
{
    public RunningGameInfo? Current { get; set; }
    public int Quits { get; private set; }
    public QuitResult Answer { get; set; } = new(true, "ended 1 process");

    public QuitResult Quit()
    {
        Quits++;
        if (Answer.Ok) Current = null;
        return Answer;
    }
}

public class QuickMenuChordTests
{
    private static GamepadState Pad(GamepadButtons b) => new(true, b, 0, 0);
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);
    private const GamepadButtons Chord = GamepadButtons.Back | GamepadButtons.Start;

    private static QuickMenuChord Primed()
    {
        var c = new QuickMenuChord();
        Assert.False(c.Update(Pad(GamepadButtons.None), Ms(0)));
        return c;
    }

    [Fact]
    public void The_chord_is_View_and_Start_held_for_half_a_second()
    {
        Assert.Equal(Chord, QuickMenuChord.Buttons);
        Assert.Equal(Ms(500), QuickMenuChord.DefaultHold);
    }

    [Fact]
    public void Holding_the_chord_fires_once_after_the_hold_time()
    {
        var c = Primed();
        Assert.False(c.Update(Pad(Chord), Ms(100)));
        Assert.False(c.Update(Pad(Chord), Ms(599)));
        Assert.True(c.Update(Pad(Chord), Ms(600)));
        Assert.False(c.Update(Pad(Chord), Ms(5000))); // still held: not again
        Assert.False(c.Update(Pad(GamepadButtons.None), Ms(5010)));
        Assert.False(c.Update(Pad(Chord), Ms(5020)));
        Assert.True(c.Update(Pad(Chord), Ms(5520)));
    }

    [Fact]
    public void A_quick_tap_or_one_button_alone_does_nothing()
    {
        var c = Primed();
        Assert.False(c.Update(Pad(Chord), Ms(10)));
        Assert.False(c.Update(Pad(GamepadButtons.None), Ms(300)));
        Assert.False(c.Update(Pad(Chord), Ms(320)));
        Assert.False(c.Update(Pad(GamepadButtons.Start), Ms(700)));  // let go of View: the hold starts again
        Assert.False(c.Update(Pad(Chord), Ms(710)));
        Assert.False(c.Update(Pad(Chord), Ms(1200)));
        Assert.True(c.Update(Pad(Chord), Ms(1210)));
        var d = Primed();
        Assert.False(d.Update(Pad(GamepadButtons.Start), Ms(10)));
        Assert.False(d.Update(Pad(GamepadButtons.Start), Ms(2000)));
        Assert.False(d.Update(Pad(GamepadButtons.Back), Ms(4000)));
    }

    [Fact]
    public void Other_buttons_held_with_the_chord_do_not_stop_it()
    {
        var c = Primed();
        Assert.False(c.Update(Pad(Chord | GamepadButtons.LeftShoulder), Ms(10)));
        Assert.True(c.Update(Pad(Chord | GamepadButtons.LeftShoulder), Ms(510)));
    }

    [Fact]
    public void A_chord_already_held_when_watching_starts_must_be_released_first()
    {
        var c = new QuickMenuChord();
        Assert.False(c.Update(Pad(Chord), Ms(0)));
        Assert.False(c.Update(Pad(Chord), Ms(2000)));
        Assert.False(c.Update(Pad(GamepadButtons.None), Ms(2010)));
        Assert.False(c.Update(Pad(Chord), Ms(2020)));
        Assert.True(c.Update(Pad(Chord), Ms(2520)));
    }

    [Fact]
    public void Reset_forgets_the_hold()
    {
        var c = Primed();
        c.Update(Pad(Chord), Ms(10));
        c.Reset();
        Assert.False(c.Update(Pad(Chord), Ms(20)));   // primes, held: must be released
        Assert.False(c.Update(Pad(Chord), Ms(2000)));
    }

    [Fact]
    public void A_disconnected_pad_counts_as_let_go()
    {
        var c = Primed();
        c.Update(Pad(Chord), Ms(10));
        Assert.False(c.Update(GamepadState.None with { Buttons = Chord }, Ms(400)));
        Assert.False(c.Update(Pad(Chord), Ms(600)));
        Assert.True(c.Update(Pad(Chord), Ms(1100)));
    }

    private static QuickMenuChord GuideChord()
    {
        var c = new QuickMenuChord(buttons: () => GamepadButtons.Guide);
        c.Update(Pad(GamepadButtons.None), Ms(0));
        return c;
    }

    [Fact]
    public void The_Xbox_button_does_nothing_unless_it_is_chosen()
    {
        var c = Primed();
        Assert.False(c.Update(Pad(GamepadButtons.Guide), Ms(10)));
        Assert.False(c.Update(Pad(GamepadButtons.Guide), Ms(5000)));
    }

    private sealed class HeldPad : IGamepad
    {
        public GamepadButtons Held { get; set; }
        public GamepadState Read() => Pad(Held);
    }

    [Fact]
    public void The_buttons_for_the_desk_work_without_a_shell_and_only_in_couch_mode()
    {
        var pad = new HeldPad();
        const GamepadButtons sticks = GamepadButtons.LeftThumb | GamepadButtons.RightThumb;
        bool couch = true;
        var p = new QuickMenuPoller(pad, new QuickMenuChord(), () => false, () => couch, new QuickMenuChord(Ms(2000), () => sticks), () => true);
        p.Step(Ms(0));
        pad.Held = sticks | Chord;
        Assert.False(p.Step(Ms(100)).Fired);
        Assert.False(p.DeskAsked);
        Assert.False(p.Step(Ms(1000)).Fired); // the quick menu needs the shell
        p.Step(Ms(2100));
        Assert.True(p.DeskAsked);
        p.Step(Ms(2200));
        Assert.False(p.DeskAsked); // once per hold
        couch = false;
        p.Step(Ms(9000));
        Assert.False(p.DeskAsked);
        Assert.False(p.Watching);
    }

    [Fact]
    public void Buttons_changed_while_watching_count_from_a_fresh_press()
    {
        var buttons = Chord;
        var c = new QuickMenuChord(buttons: () => buttons);
        c.Update(Pad(GamepadButtons.None), Ms(0));
        buttons = GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder;
        Assert.False(c.Update(Pad(buttons), Ms(100)));
        Assert.False(c.Update(Pad(buttons), Ms(2000))); // held while it was being changed
        c.Update(Pad(GamepadButtons.None), Ms(2100));
        c.Update(Pad(buttons), Ms(2200));
        Assert.True(c.Update(Pad(buttons), Ms(2700)));
        Assert.Equal("LB + RB held 500 ms", c.LastTrigger);
    }

    [Fact]
    public void The_Xbox_button_opens_at_once_when_it_is_chosen()
    {
        var c = GuideChord();
        Assert.True(c.Update(Pad(GamepadButtons.Guide), Ms(10)));
        Assert.Equal("the Xbox button pressed", c.LastTrigger);
        Assert.False(c.Update(Pad(GamepadButtons.Guide), Ms(1000)));
        Assert.False(c.Update(Pad(GamepadButtons.None), Ms(1010)));
        Assert.True(c.Update(Pad(GamepadButtons.Guide), Ms(1020)));
    }

    [Fact]
    public void The_Guide_press_that_switches_a_pad_on_does_not_open_the_menu()
    {
        var c = GuideChord();
        c.Update(GamepadState.None, Ms(10)); // the pad went to sleep
        Assert.False(c.Update(Pad(GamepadButtons.Guide), Ms(5000))); // switched on with Guide, still held
        Assert.False(c.Update(Pad(GamepadButtons.None), Ms(5200)));
        Assert.True(c.Update(Pad(GamepadButtons.Guide), Ms(6000))); // a press of its own
    }

    [Fact]
    public void The_chord_can_be_switched_off_and_the_hold_changed()
    {
        var off = new QuickMenuChord(buttons: () => GamepadButtons.None);
        off.Update(Pad(GamepadButtons.None), Ms(0));
        Assert.False(off.Update(Pad(Chord), Ms(10)));
        Assert.False(off.Update(Pad(Chord), Ms(5000)));
        Assert.False(off.Update(Pad(Chord | GamepadButtons.Guide), Ms(5010)));

        var slow = new QuickMenuChord(Ms(1000));
        slow.Update(Pad(GamepadButtons.None), Ms(0));
        slow.Update(Pad(Chord), Ms(10));
        Assert.False(slow.Update(Pad(Chord), Ms(900)));
        Assert.True(slow.Update(Pad(Chord), Ms(1010)));
        Assert.Equal(QuickMenuChord.DefaultHold, new QuickMenuChord(TimeSpan.Zero).Hold);
    }
}

public class VolumeControlTests
{
    private readonly List<string> _log = [];
    private readonly FakeVolume _volume = new();
    private VolumeControl Control() => new(_volume, ListSink.Logger(_log));

    [Fact]
    public void Up_and_down_move_one_step_and_log_before_and_after()
    {
        var v = Control();
        Assert.Equal(45, v.Up()!.Value.Percent);
        Assert.Equal(40, v.Down()!.Value.Percent);
        Assert.Contains("volume: before 40 % -> up -> after 45 %", _log);
        Assert.Contains("volume: before 45 % -> down -> after 40 %", _log);
    }

    [Fact]
    public void Steps_snap_to_the_grid_and_stop_at_the_ends()
    {
        _volume.Level = new VolumeLevel(0.37f, false);
        Assert.Equal(40, Control().Up()!.Value.Percent);
        _volume.Level = new VolumeLevel(0.99f, false);
        Assert.Equal(100, Control().Up()!.Value.Percent);
        Assert.Equal(100, Control().Up()!.Value.Percent);
        _volume.Level = new VolumeLevel(0.01f, false);
        Assert.Equal(0, Control().Down()!.Value.Percent);
        Assert.Equal(0, Control().Down()!.Value.Percent);
    }

    [Fact]
    public void Mute_toggles_and_turning_up_unmutes()
    {
        var v = Control();
        Assert.True(v.ToggleMute()!.Value.Muted);
        Assert.Contains("volume: before 40 % -> mute -> after 40 % (muted)", _log);
        var up = v.Up()!.Value;
        Assert.False(up.Muted);
        Assert.Equal(45, up.Percent);
        Assert.Equal(["mute", "unmute", "level 0.45"], _volume.Calls);
    }

    [Fact]
    public void No_device_or_a_failing_device_changes_nothing_and_is_logged()
    {
        _volume.Level = null;
        Assert.Null(Control().Up());
        Assert.Contains("volume: up: no playback device; nothing done", _log);
        _volume.Level = new VolumeLevel(0.5f, false);
        _volume.Fail = true;
        Assert.Equal(50, Control().Down()!.Value.Percent);
        Assert.Contains(_log, l => l.StartsWith("volume: down failed at 50 %"));
    }
}

public class QuickMenuModelTests
{
    private readonly List<string> _log = [];
    private readonly FakeVolume _volume = new();
    private readonly FakeGame _game = new();
    private int _deskRequests;
    private bool _agentUp = true;

    [Fact]
    public void While_surround_plays_each_speaker_gets_a_slider_in_place_of_the_volume_rows()
    {
        bool playing = false;
        var levels = new int[6];
        var set = new List<string>();
        var m = new QuickMenuModel(new VolumeControl(_volume, ListSink.Logger(_log)), _game, () => Task.FromResult(true), ListSink.Logger(_log),
            surround: new SurroundChannelsChoice(() => playing, () => levels, (b, db) => { set.Add($"{b} {db}"); levels[(int)b] = db; }));

        m.Open("guide");
        Assert.Contains(QuickMenuItem.VolumeUp, m.Items);
        Assert.False(m.ShowsChannels);
        m.Close("b");

        playing = true;
        m.Open("guide");
        Assert.True(m.ShowsChannels);
        Assert.Equal(QuickMenuModel.ChannelItems, m.Items.Take(4));
        Assert.DoesNotContain(QuickMenuItem.VolumeUp, m.Items);
        Assert.DoesNotContain(QuickMenuItem.Mute, m.Items);

        m.SetChannel(QuickMenuItem.ChannelSubwoofer, 99); // past the top: kept at +10
        Assert.Equal(["Lfe 10"], set);
        Assert.Equal(10, m.ChannelLevel(QuickMenuItem.ChannelSubwoofer));
    }

    [Fact]
    public void The_soundbar_is_one_slider_that_moves_its_three_channels_together()
    {
        // Saved apart from before (front left +2, centre +3, front right 0): one number, their average.
        var levels = new[] { 2, 0, 3, 0, 0, 0 };
        var set = new List<string>();
        var m = new QuickMenuModel(new VolumeControl(_volume, ListSink.Logger(_log)), _game, () => Task.FromResult(true), ListSink.Logger(_log),
            surround: new SurroundChannelsChoice(() => true, () => levels, (b, db) => { set.Add($"{b} {db}"); levels[(int)b] = db; }));
        m.Open("guide");

        Assert.Equal(QuickMenuItem.ChannelSoundbar, m.Items[0]);
        Assert.Equal("Soundbar", QuickMenuModel.ChannelTitle(QuickMenuItem.ChannelSoundbar));
        Assert.Equal(2, m.ChannelLevel(QuickMenuItem.ChannelSoundbar));

        m.SetChannel(QuickMenuItem.ChannelSoundbar, 4);
        Assert.Equal(["FrontLeft 4", "Centre 4", "FrontRight 4"], set);
        Assert.Equal([4, 4, 4, 0, 0, 0], levels);
        Assert.Equal(4, m.ChannelLevel(QuickMenuItem.ChannelSoundbar));
        Assert.Contains(_log, l => l.Contains("quick menu: Soundbar 4 dB"));
    }

    private QuickMenuModel Menu() => new(new VolumeControl(_volume, ListSink.Logger(_log)), _game,
        () => { _deskRequests++; return Task.FromResult(_agentUp); }, ListSink.Logger(_log));

    [Fact]
    public async Task The_fps_counter_row_switches_it_through_the_agent_and_closes_the_menu()
    {
        bool on = false, agentUp = true;
        int asked = 0;
        var m = new QuickMenuModel(new VolumeControl(_volume, ListSink.Logger(_log)), _game, () => Task.FromResult(true), ListSink.Logger(_log),
            fps: new FpsCounterChoice(() => on, () => { asked++; if (agentUp) on = !on; return Task.FromResult(agentUp); }));
        Assert.DoesNotContain(QuickMenuItem.FpsCounter, Menu().Items);
        m.Open("test");
        Assert.Contains(QuickMenuItem.FpsCounter, m.Items);
        Assert.False(m.FpsCounterOn);
        await m.Choose(QuickMenuItem.FpsCounter);
        Assert.True(on);
        Assert.False(m.IsOpen);
        Assert.Contains("quick menu: FPS counter chosen (it was off)", _log);

        agentUp = false;
        m.Open("test");
        await m.Choose(QuickMenuItem.FpsCounter);
        Assert.True(m.IsOpen);
        Assert.Contains("FPS counter cannot be switched", m.Message);
        Assert.Equal(2, asked);
    }

    /// <summary>2026-12-01: holding View + Menu brought up Windows' recent-windows list, and closing the menu gave it the focus back.</summary>
    [Theory]
    [InlineData("explorer", "XamlExplorerHostIslandWindow", "Task Switching", true)]
    [InlineData("explorer", "SomethingNew", "Task Switching", true)]
    [InlineData("explorer", "MultitaskingViewFrame", "", true)]
    [InlineData("explorer", "CabinetWClass", "Downloads", false)]
    [InlineData("RDR2", "sgaWindow", "Red Dead Redemption 2", false)]
    [InlineData("Game", "XamlExplorerHostIslandWindow", "Task Switching", false)]
    public void Windows_own_app_switchers_are_recognised(string process, string cls, string title, bool switcher) =>
        Assert.Equal(switcher, SystemSwitcher.Is(process, cls, title));

    [Theory]
    [InlineData("HISENSE (NVIDIA High Definition Audio)", "Hisense")]
    [InlineData("Denon AVR-X1800H (NVIDIA High Definition Audio)", "Denon AVR-X1800H")]
    [InlineData("Headset (Xbox Wireless Headset)", "Xbox Wireless Headset")]
    [InlineData("Headphones (2- WH-1000XM4)", "WH-1000XM4")]
    [InlineData("Speakers (Realtek(R) Audio)", "Speakers")]
    [InlineData("Speakers (High Definition Audio Device)", "Speakers")]
    [InlineData("Just a name", "Just a name")]
    // Only known brands lose their capitals; acronyms stay as Windows wrote them.
    [InlineData("SPDIF Out (Realtek(R) Audio)", "SPDIF Out")]
    [InlineData("DENON-AVR (NVIDIA High Definition Audio)", "DENON-AVR")]
    [InlineData("SAMSUNG QLED (NVIDIA High Definition Audio)", "Samsung QLED")]
    [InlineData("Speakers (ARCAM HDMI)", "ARCAM HDMI")]
    public void Sound_devices_get_the_part_of_their_name_that_tells_them_apart(string name, string shown) =>
        Assert.Equal(shown, Couch.Core.Audio.SoundDeviceNames.Short(name));

    [Fact]
    public void Sound_devices_whose_short_names_match_keep_their_full_names() =>
        Assert.Equal(["Speakers (Realtek(R) Audio)", "Speakers (High Definition Audio Device)", "Hisense"],
            Couch.Core.Audio.SoundDeviceNames.ForList([new("a", "Speakers (Realtek(R) Audio)"), new("b", "Speakers (High Definition Audio Device)"), new("c", "HISENSE (NVIDIA High Definition Audio)")]));

    // ---- Sound: where the sound plays (2026-12-01: headphones instead of the TV) ----

    private static readonly Couch.Core.Session.AudioDevice Tv = new("{tv}", "HISENSE (NVIDIA High Definition Audio)");
    private static readonly Couch.Core.Session.AudioDevice Headset = new("{headset}", "Headset (Xbox Wireless Headset)");
    private string _soundNow = "{tv}";
    private bool _soundFails;
    private bool _tvVolume = true;
    private readonly List<string> _tvPresses = [];

    private QuickMenuModel SoundMenu() => new(new VolumeControl(_volume, ListSink.Logger(_log)), _game,
        () => Task.FromResult(true), ListSink.Logger(_log),
        tvVolume: new TvVolumeChoice(k => { _tvPresses.Add(k.ToString()); return Task.FromResult(true); }, () => _tvVolume),
        sound: new SoundOutputChoice(() => [Tv, Headset], () => _soundNow, id => { if (_soundFails) return false; _soundNow = id; return true; }));

    [Fact]
    public void The_sound_row_shows_where_the_sound_plays_and_is_listed_only_with_a_choice()
    {
        Assert.DoesNotContain(QuickMenuItem.Sound, Menu().Items);
        var m = SoundMenu();
        m.Open("test");
        Assert.Contains(QuickMenuItem.Sound, m.Items);
        Assert.Equal("Hisense", m.SoundName);
    }

    [Fact]
    public async Task Choosing_headphones_moves_the_sound_there_and_back_to_the_TV()
    {
        var m = SoundMenu();
        m.Open("test");
        await m.Choose(QuickMenuItem.Sound);
        Assert.Equal(QuickMenuView.Sound, m.View);
        Assert.Equal([Tv, Headset], m.SoundDevices);
        Assert.Equal("{tv}", m.SoundCurrentId);

        _tvVolume = false; // the sound left the TV: the volume rows are Windows' again
        m.ChooseSound(Headset);
        Assert.Equal("{headset}", _soundNow);
        Assert.Equal(QuickMenuView.Menu, m.View);
        Assert.Equal("The sound now plays on Xbox Wireless Headset.", m.Message);
        Assert.Equal(["Hisense", "Xbox Wireless Headset"], m.SoundDeviceNames);
        Assert.False(m.VolumeOnTv);
        Assert.Equal(40, m.Volume!.Value.Percent);
        await m.Choose(QuickMenuItem.VolumeUp);
        Assert.Empty(_tvPresses);
        Assert.NotEmpty(_volume.Calls);
        Assert.Contains(_log, l => l.StartsWith("quick menu: sound: before Hisense") && l.Contains("chose Headset") && l.Contains("done"));

        await m.Choose(QuickMenuItem.Sound);
        _tvVolume = true;
        m.ChooseSound(Tv);
        Assert.Equal("{tv}", _soundNow);
        Assert.True(m.VolumeOnTv);
    }

    [Fact]
    public async Task The_sound_list_goes_back_with_B_and_says_when_nothing_changed_or_it_failed()
    {
        var m = SoundMenu();
        m.Open("test");
        await m.Choose(QuickMenuItem.Sound);
        m.Back();
        Assert.Equal(QuickMenuView.Menu, m.View);

        await m.Choose(QuickMenuItem.Sound);
        m.ChooseSound(Tv);
        Assert.Equal("The sound already plays on Hisense.", m.Message);

        _soundFails = true;
        await m.Choose(QuickMenuItem.Sound);
        m.ChooseSound(Headset);
        Assert.Equal("{tv}", _soundNow);
        Assert.Equal("The sound could not be moved to Xbox Wireless Headset.", m.Message);
    }

    [Fact]
    public void Opening_reads_the_game_and_volume_and_lists_quit_only_while_a_game_runs()
    {
        var m = Menu();
        m.Open("test");
        Assert.Equal(QuickMenuView.Menu, m.View);
        Assert.Equal(40, m.Volume!.Value.Percent);
        Assert.DoesNotContain(QuickMenuItem.QuitGame, m.Items);
        Assert.Equal(QuickMenuItem.Close, m.Items[^1]);
        m.Close("test");

        _game.Current = new RunningGameInfo("steam:1", "Ember");
        m.Open("test");
        Assert.Equal("Ember", m.Game!.Name);
        Assert.Contains(QuickMenuItem.QuitGame, m.Items);
        Assert.Contains("quick menu: opened (test); game: Ember (steam:1); volume: 40 %", _log);
    }

    [Fact]
    public void The_time_line_shows_only_with_the_setting_and_says_how_long_the_game_has_run()
    {
        var now = new DateTime(2026, 12, 9, 2, 30, 0, DateTimeKind.Utc);
        var us = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        string time = Couch.Core.Support.ClockWords.Time(now.ToLocalTime(), us);
        var off = Menu();
        off.Open("test");
        Assert.Null(off.TimeLine(us)); // QuickMenuShowsTime is off by default

        var m = new QuickMenuModel(new VolumeControl(_volume, ListSink.Logger(_log)), _game, () => Task.FromResult(true), ListSink.Logger(_log))
        {
            ShowsTime = true,
            UtcNow = () => now,
        };
        m.Open("test");
        Assert.Equal(time, m.TimeLine(us)); // no game: just the time
        m.Close("test");
        _game.Current = new RunningGameInfo("steam:1", "Ember", now.AddMinutes(-72));
        m.Open("test");
        Assert.Equal(time + " · Playing for 1 h 12 min", m.TimeLine(us));
        m.Close("test");
        _game.Current = new RunningGameInfo("steam:1", "Ember"); // start not known
        m.Open("test");
        Assert.Equal(time, m.TimeLine(us));
    }

    [Fact]
    public async Task Volume_items_change_the_volume_and_keep_the_menu_open()
    {
        var m = Menu();
        m.Open("test");
        await m.Choose(QuickMenuItem.VolumeUp);
        await m.Choose(QuickMenuItem.VolumeUp);
        Assert.Equal(50, m.Volume!.Value.Percent);
        await m.Choose(QuickMenuItem.VolumeDown);
        await m.Choose(QuickMenuItem.Mute);
        Assert.True(m.Volume!.Value.Muted);
        Assert.Equal(QuickMenuView.Menu, m.View);
    }

    [Fact]
    public async Task Quitting_asks_first_and_cancel_goes_back_to_the_menu()
    {
        _game.Current = new RunningGameInfo("steam:1", "Ember");
        var m = Menu();
        m.Open("test");
        await m.Choose(QuickMenuItem.QuitGame);
        Assert.Equal(QuickMenuView.ConfirmQuit, m.View);
        Assert.Equal(0, _game.Quits);

        m.Back();   // B on the question: back to the menu, not closed
        Assert.Equal(QuickMenuView.Menu, m.View);
        Assert.Equal(0, _game.Quits);

        await m.Choose(QuickMenuItem.QuitGame);
        m.CancelQuit();
        Assert.Equal(QuickMenuView.Menu, m.View);
        Assert.Equal(0, _game.Quits);
    }

    [Fact]
    public async Task Confirming_quits_the_game_and_closes()
    {
        _game.Current = new RunningGameInfo("steam:1", "Ember");
        var m = Menu();
        string? closedWhy = null;
        m.Closed += why => closedWhy = why;
        m.Open("test");
        await m.Choose(QuickMenuItem.QuitGame);
        Assert.True(m.ConfirmQuit().Ok);
        Assert.Equal(1, _game.Quits);
        Assert.False(m.IsOpen);
        Assert.Equal("game quit", closedWhy);
    }

    [Fact]
    public async Task A_quit_that_fails_says_so_and_stays_open()
    {
        _game.Current = new RunningGameInfo("steam:1", "Ember");
        _game.Answer = new(false, "could not end Ember");
        var m = Menu();
        m.Open("test");
        await m.Choose(QuickMenuItem.QuitGame);
        Assert.False(m.ConfirmQuit().Ok);
        Assert.Equal(QuickMenuView.Menu, m.View);
        Assert.Contains("could not end Ember", m.Message);
    }

    [Fact]
    public async Task Confirm_does_nothing_unless_asked()
    {
        _game.Current = new RunningGameInfo("steam:1", "Ember");
        var m = Menu();
        m.Open("test");
        Assert.False(m.ConfirmQuit().Ok);
        Assert.Equal(0, _game.Quits);
        m.Close("test");
        await m.Choose(QuickMenuItem.QuitGame); // closed: ignored
        Assert.Equal(QuickMenuView.Closed, m.View);
    }

    [Fact]
    public async Task Exit_to_desktop_asks_first_then_asks_the_agent_and_closes_or_explains()
    {
        var m = Menu();
        m.Open("test");
        // The question first, as the main menu asks it (rc.44 UI review): nothing sent yet.
        await m.Choose(QuickMenuItem.BackToDesk);
        Assert.Equal(QuickMenuView.ConfirmDesk, m.View);
        Assert.Equal(0, _deskRequests);
        Assert.True(await m.ConfirmDesk());
        Assert.Equal(1, _deskRequests);
        Assert.False(m.IsOpen);

        _agentUp = false;
        m.Open("test");
        await m.Choose(QuickMenuItem.BackToDesk);
        Assert.False(await m.ConfirmDesk());
        Assert.True(m.IsOpen);
        Assert.Equal(QuickMenuView.Menu, m.View);
        Assert.Contains("not running", m.Message);
    }

    [Fact]
    public async Task Stay_or_B_on_the_exit_question_goes_back_to_the_menu_and_sends_nothing()
    {
        var m = Menu();
        m.Open("test");
        await m.Choose(QuickMenuItem.BackToDesk);
        m.CancelDesk();
        Assert.Equal(QuickMenuView.Menu, m.View);
        await m.Choose(QuickMenuItem.BackToDesk);
        m.Back();
        Assert.Equal(QuickMenuView.Menu, m.View);
        Assert.True(m.IsOpen);
        Assert.Equal(0, _deskRequests);
        Assert.False(await m.ConfirmDesk()); // nothing to confirm from the menu
        Assert.Equal(0, _deskRequests);
    }

    [Fact]
    public async Task An_answer_that_comes_after_the_menu_closed_does_not_open_it_again()
    {
        var answer = new TaskCompletionSource<bool>();
        int asked = 0;
        var m = new QuickMenuModel(new VolumeControl(_volume, ListSink.Logger(_log)), _game, () => { asked++; return answer.Task; }, ListSink.Logger(_log));
        m.Open("test");
        await m.Choose(QuickMenuItem.BackToDesk);
        var waiting = m.ConfirmDesk();
        Assert.False(await m.ConfirmDesk()); // pressed again while the agent is asked: asked once
        Assert.Equal(1, asked);
        m.Close("View tapped");
        answer.SetResult(false);
        Assert.False(await waiting);
        Assert.Equal(QuickMenuView.Closed, m.View);
    }

    [Fact]
    public async Task Toggle_back_and_close_item_close_the_menu()
    {
        var m = Menu();
        m.Toggle("chord");
        Assert.True(m.IsOpen);
        m.Toggle("chord");
        Assert.False(m.IsOpen);
        m.Open("test");
        m.Back();
        Assert.False(m.IsOpen);
        m.Open("test");
        await m.Choose(QuickMenuItem.Close);
        Assert.False(m.IsOpen);
    }
}

public class QuickMenuDryRunTests
{
    [Fact]
    public void A_dry_run_volume_pretends_and_never_changes_the_real_one()
    {
        var lines = new List<string>();
        var real = new FakeVolume();
        var dry = new QuickMenuDryRun.Volume(real, ListSink.Logger(lines));
        var control = new VolumeControl(dry, ListSink.Logger(lines));
        Assert.Equal(45, control.Up()!.Value.Percent);
        Assert.True(control.ToggleMute()!.Value.Muted);
        Assert.Empty(real.Calls);
        Assert.Equal(new VolumeLevel(0.40f, false), real.Level);
        Assert.Contains("dry-run: would set the volume to 45 %", lines);
        Assert.Contains("dry-run: would mute the sound", lines);
    }

    [Fact]
    public void A_dry_run_quit_ends_nothing()
    {
        var lines = new List<string>();
        var real = new FakeGame { Current = new RunningGameInfo("steam:1", "Ember") };
        var dry = new QuickMenuDryRun.Game(real, ListSink.Logger(lines));
        Assert.True(dry.Quit().Ok);
        Assert.Equal(0, real.Quits);
        Assert.Contains("dry-run: would end Ember (steam:1)", lines);
        Assert.False(new QuickMenuDryRun.Game(new FakeGame(), ListSink.Logger(lines)).Quit().Ok);
    }
}

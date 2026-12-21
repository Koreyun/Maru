using Couch.Core.Audio;
using Couch.Core.Input;
using Couch.Core.Ipc;
using Couch.Core.QuickMenu;
using Couch.Core.Settings;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Tests.Fakes;

namespace Couch.Tests.Shell;

/// <summary>
/// The shell's side of the TV's volume: when the buttons go to
/// the TV, what goes to the agent (never to a TV: the agent here is a list), the toast, the quick
/// menu's rows, and LB/RB repeating only in the player.
/// </summary>
public class TvVolumeShellTests
{
    private static readonly SoundOutput TvOut = new("{tv}", "HISENSE (NVIDIA High Definition Audio)");
    private static readonly DateTime T0 = new(2026, 11, 17, 3, 0, 0, DateTimeKind.Utc);

    private sealed class Rig
    {
        public CouchSettings Settings = TestPc.After(new() { ControlTvVolume = true });
        public bool InCouch = true;
        public SoundOutput? Output = TvOut;
        public bool AgentThere = true;
        public DateTime Now = T0;
        public int Reads;
        public List<IpcMessage> Sent { get; } = [];
        public List<string> Toasts { get; } = [];
        public List<string> Log { get; } = [];

        public ShellTvVolume Make() => new(() => Settings, () => InCouch, () => { Reads++; return Output; },
            m => { if (AgentThere) Sent.Add(m); return Task.FromResult(AgentThere); }, Toasts.Add, ListSink.Logger(Log), () => Now);
    }

    [Fact]
    public void Presses_go_to_the_agent_with_a_toast_when_the_sound_goes_to_the_TV()
    {
        var rig = new Rig();
        var tv = rig.Make();
        Assert.True(tv.Step(1, "RB in the player"));
        var m = Assert.IsType<TvVolumeRequest>(Assert.Single(rig.Sent));
        Assert.Equal("up", m.Key);
        Assert.Equal(["TV volume up"], rig.Toasts);
        Assert.Contains(rig.Log, l => l.Contains("tv volume: to the TV"));
    }

    [Fact]
    public void Nothing_is_sent_when_the_setting_is_off_or_at_the_desk_or_to_other_speakers()
    {
        foreach (var rig in new[]
                 {
                     new Rig { Settings = TestPc.Settings },
                     new Rig { InCouch = false },
                     new Rig { Output = new SoundOutput("{desk}", "Speakers (Realtek(R) Audio)") },
                     new Rig { Settings = TestPc.After(new CouchSettings { ControlTvVolume = true, AudioPassthroughDevices = ["{tv}|eac3"] }) },
                 })
        {
            Assert.False(rig.Make().Step(1, "RB"));
            Assert.Empty(rig.Sent);
            Assert.Empty(rig.Toasts);
        }
    }

    [Fact]
    public void The_sound_device_is_read_at_most_once_a_second_while_a_button_is_held()
    {
        var rig = new Rig();
        var tv = rig.Make();
        for (int i = 0; i < 18; i++) { tv.Step(1, "RB held"); rig.Now = rig.Now.AddMilliseconds(55); }
        Assert.Equal(1, rig.Reads);
        Assert.Equal(18, rig.Sent.Count); // the agent coalesces them (TvVolumeThrottle)
        rig.Now = T0.AddSeconds(1.1);
        tv.Step(1, "RB held");
        Assert.Equal(2, rig.Reads);
    }

    [Fact]
    public async Task Without_the_agent_nothing_is_toasted()
    {
        var rig = new Rig { AgentThere = false };
        Assert.False(await rig.Make().Press(TvVolumeKey.Mute, "the quick menu"));
        Assert.Empty(rig.Toasts);
        Assert.Contains(rig.Log, l => l.Contains("not sent"));
    }

    // ---- the quick menu ----

    private sealed class WindowsVolumeUntouched : ISystemVolume
    {
        public int Reads;
        public VolumeLevel? Read() { Reads++; return new VolumeLevel(0.5f, false); }
        public void SetLevel(float scalar) => throw new InvalidOperationException("Windows' volume must not change");
        public void SetMuted(bool muted) => throw new InvalidOperationException("Windows' volume must not change");
    }

    [Fact]
    public async Task The_quick_menus_volume_rows_press_the_TVs_keys_instead_of_Windows_volume()
    {
        var pressed = new List<TvVolumeKey>();
        var windows = new WindowsVolumeUntouched();
        var log = Serilog.Core.Logger.None;
        var m = new QuickMenuModel(new VolumeControl(windows, log), NoRunningGame.Instance, () => Task.FromResult(true), log,
            tvVolume: new TvVolumeChoice(k => { pressed.Add(k); return Task.FromResult(true); }));
        m.Open("test");
        Assert.True(m.VolumeOnTv);
        Assert.Null(m.Volume);
        Assert.Equal(0, windows.Reads);
        await m.Choose(QuickMenuItem.VolumeUp);
        Assert.Equal("TV volume up", m.Message);
        await m.Choose(QuickMenuItem.VolumeDown);
        await m.Choose(QuickMenuItem.Mute);
        Assert.Equal([TvVolumeKey.Up, TvVolumeKey.Down, TvVolumeKey.Mute], pressed);
        Assert.True(m.IsOpen);
    }

    [Fact]
    public async Task The_quick_menu_says_so_when_the_TVs_volume_could_not_be_pressed()
    {
        var log = Serilog.Core.Logger.None;
        var m = new QuickMenuModel(new VolumeControl(new WindowsVolumeUntouched(), log), NoRunningGame.Instance, () => Task.FromResult(true), log,
            tvVolume: new TvVolumeChoice(_ => Task.FromResult(false)));
        m.Open("test");
        await m.Choose(QuickMenuItem.VolumeDown);
        Assert.Equal(QuickMenuModel.TvVolumeMissing, m.Message);
    }

    // ---- LB and RB repeat only where they are the volume ----

    private static GamepadState Pad(GamepadButtons b = GamepadButtons.None) => new(true, b, 0, 0);
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void A_held_RB_fires_once_on_the_tabs_and_repeats_in_the_player()
    {
        var tabs = new GamepadNavigator();
        tabs.Update(Pad(), Ms(0));
        Assert.Equal([NavAction.NextTab], tabs.Update(Pad(GamepadButtons.RightShoulder), Ms(10)));
        Assert.Empty(tabs.Update(Pad(GamepadButtons.RightShoulder), Ms(1000)));

        var player = new GamepadNavigator { ShouldersRepeat = true };
        player.Update(Pad(), Ms(0));
        Assert.Equal([NavAction.NextTab], player.Update(Pad(GamepadButtons.RightShoulder), Ms(10)));
        Assert.Empty(player.Update(Pad(GamepadButtons.RightShoulder), Ms(300)));
        Assert.Equal([NavAction.NextTab], player.Update(Pad(GamepadButtons.RightShoulder), Ms(410)));
        Assert.Equal([NavAction.NextTab], player.Update(Pad(GamepadButtons.RightShoulder), Ms(520)));
        Assert.Empty(player.Update(Pad(), Ms(600)));
        Assert.Equal([NavAction.PreviousTab], player.Update(Pad(GamepadButtons.LeftShoulder), Ms(610)));
    }

    [Fact]
    public void Only_the_player_asks_for_repeating_shoulders()
    {
        var pages = typeof(Couch.Shell.Pages.Media.PlayerPage).Assembly.GetTypes()
            .Where(t => typeof(IRepeatsShoulders).IsAssignableFrom(t) && !t.IsInterface);
        Assert.Equal([typeof(Couch.Shell.Pages.Media.PlayerPage)], pages);
    }

    [Fact]
    public void The_button_model_documents_it()
    {
        var lb = ControllerMap.All.Single(l => l.Button == "LB, RB");
        Assert.Contains("Player: the TV's volume", lb.Exceptions);
    }
}

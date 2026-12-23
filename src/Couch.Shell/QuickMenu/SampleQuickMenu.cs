using System.Threading.Tasks;
using Couch.Core.Power;
using Couch.Core.QuickMenu;

namespace Couch.Shell.QuickMenu;

/// <summary>A quick menu with nothing real behind it, for the gallery and screenshots: pretend volume, pretend game.</summary>
public static class SampleQuickMenu
{
    /// <param name="time">The QuickMenuShowsTime setting on, the game started 1 h 12 min ago.</param>
    /// <param name="full">Every row the live menu has with the agent running: mouse mode, sound, FPS counter and Power.</param>
    /// <param name="surround">Surround plays: a slider per speaker in place of the volume.</param>
    /// <param name="confirmExit">Showing "Exit to desktop?".</param>
    /// <param name="places">Over Maru's own pages: Go to, on Games.</param>
    /// <param name="app">Over this web app: Back to Maru.</param>
    /// <param name="goTo">Showing the Go to list.</param>
    public static QuickMenuModel Model(string? gameName, bool confirmQuit = false, Couch.Core.Audio.NowPlaying? music = null, bool sound = false, bool time = false,
        bool full = false, bool surround = false, bool confirmExit = false, bool places = false, string? app = null, bool goTo = false)
    {
        var log = Serilog.Core.Logger.None;
        var model = new QuickMenuModel(new VolumeControl(new PretendVolume(), log),
            new PretendGame(gameName, time ? System.DateTime.UtcNow.AddMinutes(-72) : null), () => Task.FromResult(true), log,
            power: full ? new PowerMenuModel(new PretendPower(), log) : null,
            mouseMode: full ? new MouseModeChoice(() => false, () => Task.FromResult(true)) : null,
            music: music is null ? null : new MusicChoice((_, _) => Task.FromResult(true)),
            sound: sound || full ? new SoundOutputChoice(() => SampleDevices, () => SampleDevices[0].Id, _ => true) : null,
            fps: full ? new FpsCounterChoice(() => true, () => Task.FromResult(true)) : null,
            surround: surround ? new SurroundChannelsChoice(() => true, () => [0, 2, 0, -3, -3, 4], (_, _) => { }) : null)
        {
            ShowsTime = time,
            Places = places || goTo ? SamplePlaces : [],
            App = app is null ? null : new WebAppChoice(app, () => true),
        };
        model.Open("sample");
        model.ShowMusic(music);
        if (confirmQuit && gameName is not null) _ = model.Choose(QuickMenuItem.QuitGame);
        if (sound) _ = model.Choose(QuickMenuItem.Sound);
        if (confirmExit) _ = model.Choose(QuickMenuItem.BackToDesk);
        if (goTo) _ = model.Choose(QuickMenuItem.GoTo);
        return model;
    }

    /// <summary>Every place Go to can hold, seen from Games.</summary>
    public static readonly System.Collections.Generic.IReadOnlyList<QuickMenuPlace> SamplePlaces =
    [
        new("Home", "IconHome", false, () => { }), new("Games", "IconLibrary", true, () => { }), new("Watch", "IconFilm", false, () => { }),
        new("Music", "IconMusic", false, () => { }), new("Search", "IconSearch", false, () => { }), new("Settings", "IconSettings", false, () => { }),
        new("Surprise me", "IconDice", false, () => { }),
    ];

    /// <summary>A song on the PC for the pictures: a long title, so larger text shows the ellipsis.</summary>
    public static readonly Couch.Core.Audio.NowPlaying SampleSong = new("Spotify.exe",
        "Everything In Its Right Place (Live at the Hollywood Bowl, Extended)", "The Midnight Orchestra", "Spotify", Playing: true, ArtFile: "sample:song", CanNext: true, CanPrevious: true);

    /// <summary>Sound devices for the pictures: the TV (in use), a receiver and a headset.</summary>
    public static readonly System.Collections.Generic.IReadOnlyList<Couch.Core.Session.AudioDevice> SampleDevices =
    [
        new("{tv}", "HISENSE (NVIDIA High Definition Audio)"),
        new("{receiver}", "Denon AVR-X1800H (NVIDIA High Definition Audio)"),
        new("{headset}", "Headset (Xbox Wireless Headset)"),
    ];

    private sealed class PretendVolume : ISystemVolume
    {
        private VolumeLevel _level = new(0.45f, false);
        public VolumeLevel? Read() => _level;
        public void SetLevel(float scalar) => _level = _level with { Scalar = scalar };
        public void SetMuted(bool muted) => _level = _level with { Muted = muted };
    }

    private sealed class PretendGame(string? name, System.DateTime? started = null) : IRunningGame
    {
        public RunningGameInfo? Current => name is null ? null : new RunningGameInfo("sample:1", name, started);
        public QuitResult Quit() => new(true, "sample");
    }

    private sealed class PretendPower : IPowerHost
    {
        public bool TvControl => true;
        public Task<bool> Request(PowerAction action, string why) => Task.FromResult(true);
        public SleepTimer Timer { get; } = new(Serilog.Core.Logger.None);
        public PlayingNow? Playing => null;
        public System.DateTime UtcNow => System.DateTime.UtcNow;
    }
}

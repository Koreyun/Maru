using System.Linq;
using System;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Couch.Core.Input;
using Couch.Core.Ipc;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.QuickMenu;
using Couch.Core.Settings;
using Couch.Library.Launching;
using Couch.Library.Windows;
using Couch.Platform.Windows;
using Couch.Platform.Windows.Audio;
using Couch.Platform.Windows.Desktop;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Serilog;

namespace Couch.Shell.QuickMenu;

/// <summary>
/// Runs the quick menu in the shell. The agent watches the controller for the chord and sends
/// ShowQuickMenu; this opens the menu over whatever is in front (a game, a web app, or the shell), takes
/// the focus only then, and on close hides it and gives the focus back to the window that had
/// it, logging both. Volume and quit act for real only when the agent runs with --live;
/// otherwise they are dry runs (QuickMenuDryRun), like everything else in Couch.
/// The running game is the one the games screens' Play controller is following.
/// </summary>
public sealed class QuickMenuHost
{
    private readonly ShellHost _host;
    private readonly ILogger _log;
    private readonly ISystemVolume? _volume;
    private readonly Couch.Core.Session.IAudio? _audio;
    private readonly IForegroundWindows? _foreground;
    private readonly TrackedGame? _game;
    private QuickMenuWindow? _window;
    private QuickMenuModel? _model;
    private QuickMenuPanel? _panel;
    private nint _previous;
    private readonly IGameWindow? _gameWindow;
    private Avalonia.Media.Imaging.WriteableBitmap? _picture;

    public QuickMenuHost(ShellHost host)
    {
        _host = host;
        _log = host.Log;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            bool tapAlt = true;
            try { tapAlt = new SettingsLoader(new PhysicalFileSystem(), WindowsAppPaths.Create()).Load().Settings.QuickMenuTapAltForFocus; }
            catch (Exception ex) { _log.Warn("quick menu: could not read settings, using defaults: " + ex.Message); }
            _volume = new WindowsVolume();
            _audio = new WindowsAudio();
            var foreground = new WindowsForeground(tapAlt);
            // The last app in front, so closing the menu never lands in Windows' app switcher.
            foreground.RememberForeground(h => _window is { } w && h == w.Handle);
            _foreground = foreground;
            _gameWindow = new WindowsGameWindow();
            _game = new TrackedGame(new WindowsProcessWatcher(), _log);
            _log.Line($"quick menu: ready (QuickMenuTapAltForFocus = {tapAlt})");
        }
        // The agent's answer to "what plays" (on the interface thread, like every agent message).
        host.AgentMessage += m => { if (m is NowPlayingStatus s) _model?.ShowMusic(s.Now); };
    }

    public bool IsOpen => _model?.IsOpen ?? false;

    /// <summary>Open and its window has the focus: the controller drives the menu, not the page below.</summary>
    public bool IsActive => IsOpen && (_window?.IsActive ?? false);

    /// <summary>Raised when the quick menu window gets the focus (the host forgets held buttons).</summary>
    public event Action? Activated;

    /// <summary>Raised when the quick menu has closed (its window hidden).</summary>
    public event Action? Closed;

    public void Toggle(string why)
    {
        if (IsOpen) { PlayBack(); _model!.Close(why); }
        else Open(why);
    }

    /// <summary>
    /// The quick menu sounds as a sheet does (NavigationFrame): Select as it opens, Back as B
    /// or the toggle closes it or steps back inside it. Moves and presses sound through its rows.
    /// </summary>
    private static void PlayBack() => Design.Controls.CouchSounds.Player.Play(Couch.Core.Design.UiSound.Back);

    public void Open(string why)
    {
        if (IsOpen) return;
        var took = System.Diagnostics.Stopwatch.StartNew();
        bool live = _host.AgentLive;
        // QuickMenuShowsTime: read first, so the game's start is looked up only when the menu shows it.
        bool showsTime = ShowsTime();
        if (_game is not null) _game.LooksUpStart = showsTime;
        var play = Pages.Home.HomeRoutes.For(_host).Play;
        // A web app is not a game to quit: its card is Back to Maru.
        var apps = Pages.Apps.WebAppsShell.For(_host);
        var app = apps.Run?.Current;
        var game = CurrentGame();
        // Maru's own pages are in front, as far as they lead anywhere (ShellController.Places).
        bool own = app is null && (_host.Window.IsActive || play?.IsPlaying != true);
        ISystemVolume volume = _volume is null ? new NoVolume()
            : live ? _volume : new QuickMenuDryRun.Volume(_volume, _log);
        IRunningGame running = live ? game : new QuickMenuDryRun.Game(game, _log);
        _log.Line($"quick menu: opening ({(live ? "live" : "dry run: volume and quit are only logged")})");

        _model = new QuickMenuModel(new VolumeControl(volume, _log), running, () => _host.SendToAgent(new UserChoseDesk()), _log, _host.Power.Model,
            _host.AgentConnected ? new MouseModeChoice(() => _host.MouseModeOn ?? false, () => _host.SendToAgent(new ToggleMouseMode("the quick menu"))) : null,
            // The TV's own volume when the sound goes straight to it (ControlTvVolume); the agent presses the keys, or logs them in a dry run.
            // Asked again on each press: the Sound row may move the sound to headphones while the menu is open.
            _host.TvVolume.ToTv ? new TvVolumeChoice(key => _host.TvVolume.Press(key, "the quick menu"), () => _host.TvVolume.ToTv) : null,
            // Now playing: the agent reads Windows' media sessions and presses their buttons (or logs them in a dry run).
            _host.AgentConnected ? new MusicChoice((session, action) => _host.SendToAgent(new MediaControl(session, action))) : null,
            // Sound: where the sound plays (the TV, headphones); the desk's devices come back when couch mode ends.
            SoundChoice(live),
            // The FPS counter in the corner (the agent counts and draws it).
            _host.AgentConnected ? new FpsCounterChoice(() => _host.FpsCounterOn ?? false, () => _host.SendToAgent(new ToggleFpsCounter("the quick menu"))) : null,
            // While surround plays in Maru's player: a slider per channel, heard at once and saved (SurroundChannelLevels).
            SurroundChannels())
        {
            // The time and how long the game has run, under the title (QuickMenuShowsTime, off by default).
            ShowsTime = showsTime,
            Places = own ? _host.Controller.Places() : [],
            Profile = own && _host.Profiles is { } p ? new ProfileChoice(p.Current, p.Open) : null,
            Said = own ? text => _host.Frame.ShowToast(text) : null,
            App = app is null ? null : new WebAppChoice(app.Name, () =>
            {
                _keepsFront = 0; // Maru takes the front on purpose now
                if (!apps.TryReturn($"{QuickMenuPanel.BackToMaruTitle} in the quick menu")) return false;
                _previous = 0; // the shell has the front now: the focus does not go back to the app
                return true;
            }),
        };
        _model.Closed += OnClosed;
        double made = took.Elapsed.TotalMilliseconds;
        _model.Open(why);
        double opened = took.Elapsed.TotalMilliseconds;
        Design.Controls.CouchSounds.Player.Play(Couch.Core.Design.UiSound.Select);
        _panel = new QuickMenuPanel(_model);
        double built = took.Elapsed.TotalMilliseconds;

        // Over a playing film the menu's window would not be seen: the page steps the video aside first.
        WindowAbove.Tell(_host.Frame.CurrentPage, true, "the quick menu opened");
        bool firstWindow = _window is null;
        var window = Window();
        double windowMade = took.Elapsed.TotalMilliseconds;
        // It slides in from the foot with the side panels' own motion; one still on its way out gives way to this one.
        _leaving?.Dispose();
        _leaving = null;
        Design.Controls.SidePanelMotion.StartAway(_panel);
        window.ShowPanel(_panel);
        // Opened again before the focus went back: it is still the menu's own, and goes back to the same window.
        nint waiting = _handBack is null ? 0 : _previous;
        _handBack?.Dispose();
        _handBack = null;
        _hideAfterHandBack = false;
        _previous = _foreground?.Foreground() ?? 0;
        if (waiting != 0 && _previous == window.Handle) _previous = waiting;
        string before = _foreground?.Describe(_previous) ?? "?";
        if (_foreground is not null && _previous != 0)
        {
            // Windows' app switcher may be up (the chord opens it on some Windows 11 builds):
            // the focus goes back to the app under it when the menu closes, not to the switcher.
            nint under = _foreground.UnderSwitcher(_previous);
            if (under != _previous)
            {
                _log.Line($"quick menu: {before} is Windows' app switcher; the focus goes back to {_foreground.Describe(under)} when the menu closes");
                _previous = under;
            }
        }
        KeepPicture(window, app is null && play?.IsPlaying == true);
        window.PlaceOnMainDisplay();
        window.Topmost = true;
        window.Show();
        window.Activate();
        if (_foreground is not null && _foreground.Foreground() != window.Handle)
        {
            bool front = _foreground.BringToFront(window.Handle);
            _log.Line($"quick menu: asked Windows for the focus: {(front ? "given" : "refused")}");
        }
        // Over a game or an app only: over Maru's own pages the main window may have the front.
        _keepsFront = _previous != 0 && _previous != MainHandle ? FrontTries : 0;
        _openFor.Restart();
        _log.Line($"quick menu: focus before {before}; now {_foreground?.Describe(_foreground.Foreground()) ?? "?"}");
        // Where the open's time went on the interface thread (the first open was 60 to 80 ms in the
        // navigation profile, over the 50 ms budget).
        _log.Line($"quick menu: open took {took.Elapsed.TotalMilliseconds:0} ms on the interface thread (choices {made:0}, model {opened - made:0}, rows {built - opened:0}, window {windowMade - built:0}{(firstWindow ? " (made now)" : "")}, shown {took.Elapsed.TotalMilliseconds - windowMade:0})");
        var panel = _panel;
        Dispatcher.UIThread.Post(() => Design.Controls.SidePanelMotion.In(panel), DispatcherPriority.Render);
        Dispatcher.UIThread.Post(() => _panel?.FocusFirst(), DispatcherPriority.Loaded);
        AskWhatPlays("the quick menu opened");
        _musicLook ??= new DispatcherTimer(MusicLookEvery, DispatcherPriority.Background, (_, _) => AskWhatPlays(null));
        _musicLook.Start();
    }

    /// <summary>A game that minimises does so at once; one still there this long after the menu opened is shown live.</summary>
    private static readonly TimeSpan MinimisesWithin = TimeSpan.FromMilliseconds(700);
    /// <summary>The picture stays this long after the game's window is back, so it has drawn, and never longer than PictureAtMost.</summary>
    private static readonly TimeSpan DrawnAfter = TimeSpan.FromMilliseconds(400), PictureAtMost = TimeSpan.FromSeconds(3);

    /// <summary>Takes what the game shows, before the menu's window takes the focus, and puts it behind the menu (QuickMenuKeepsGamePicture).</summary>
    private void KeepPicture(QuickMenuWindow window, bool overGame)
    {
        // Opened again while the last picture still stands: that is the game's picture.
        if (_picture is not null && overGame) { LookAtGame(window); return; }
        DropPicture();
        if (!overGame || _gameWindow is null || _previous == 0 || _previous == MainHandle) return;
        var took = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!global::Couch.Shell.Pages.Settings.SettingsRoutes.For(_host).Store.Load().QuickMenuKeepsGamePicture) return;
            if (_gameWindow.Take(_previous) is not { } shot) { _log.Line("quick menu: no picture of the game taken (not over the whole screen, or Windows refused)"); return; }
            double taken = took.Elapsed.TotalMilliseconds;
            if (shot.Blank) { _log.Line("quick menu: the picture of the game came out black; not shown"); return; }
            var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(shot.Width, shot.Height), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
            using (var to = bitmap.Lock())
                for (int y = 0; y < shot.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(shot.Pixels, y * shot.Width * 4, to.Address + y * to.RowBytes, shot.Width * 4);
            _picture = bitmap;
            window.Behind = bitmap;
            _log.Line($"quick menu: the game's picture ({shot.Width} x {shot.Height}) is behind the menu ({shot.How}), taken in {taken:0} ms, ready in {took.Elapsed.TotalMilliseconds:0} ms (QuickMenuKeepsGamePicture)");
            LookAtGame(window);
        }
        catch (Exception ex)
        {
            DropPicture();
            _log.Warn("quick menu: no picture of the game: " + ex.Message);
        }
    }

    /// <summary>A game that has not minimised is shown itself, behind the see-through menu.</summary>
    private void LookAtGame(QuickMenuWindow window)
    {
        nint game = _previous;
        DispatcherTimer.RunOnce(() =>
        {
            if (!IsOpen || _picture is null || _previous != game || _gameWindow is null) return;
            if (_gameWindow.Minimised(game)) { _log.Line("quick menu: the game has minimised; its picture stays behind the menu"); return; }
            _log.Line("quick menu: the game is still on screen; its picture is taken away");
            DropPicture();
        }, MinimisesWithin);
    }

    private void DropPicture()
    {
        if (_window is not null) _window.Behind = null;
        _picture?.Dispose();
        _picture = null;
    }

    /// <summary>Hides the menu's window; with the game's picture in it, only once the game is back on screen (or gone).</summary>
    private void HideWhenGameIsBack()
    {
        _leaving = null;
        // A window hidden while it has the focus hands it on by itself, before the button is let go.
        if (_handBack is not null) { _hideAfterHandBack = true; return; }
        if (_picture is null || _gameWindow is null || _foreground is null) { HideWindow(); return; }
        nint game = _previous;
        var since = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan? back = null;
        _leaving = DispatcherTimer.Run(() =>
        {
            bool there = _foreground.Exists(game);
            if (there && back is null && !_gameWindow.Minimised(game) && _foreground.Foreground() == game) back = since.Elapsed;
            if (there && since.Elapsed < PictureAtMost && (back is null || since.Elapsed - back < DrawnAfter)) return true;
            _log.Line($"quick menu: the game's picture is taken away {since.ElapsedMilliseconds} ms after the menu went ({(!there ? "the game's window has gone" : back is null ? "the game did not come back in time" : "the game is back")})");
            HideWindow();
            return false;
        }, TimeSpan.FromMilliseconds(30));
    }

    /// <summary>How many times an open menu takes the front back from another window: enough for a game that minimizes, never a tug of war.</summary>
    private const int FrontTries = 3;
    private int _keepsFront;

    private nint MainHandle => _host.Window.TryGetPlatformHandle()?.Handle ?? 0;

    /// <summary>
    /// A full-screen game may minimize as the menu takes the front, and Windows then activates Maru's main
    /// window, which covers the menu with the loading screen (Overcooked, 2026-12-23). The menu goes back on top.
    /// </summary>
    private void MainWindowActivated() => TakeFrontBack(evenIfInFront: true);

    /// <summary>
    /// Windows may activate any window that was open at the desk instead, as the game minimises: the menu
    /// still showed, but the controller did nothing in it. Only right after the open, and never from the game itself.
    /// </summary>
    private void MenuDeactivated()
    {
        if (!IsOpen || _keepsFront <= 0 || _openFor.Elapsed > FrontWithin) return;
        Dispatcher.UIThread.Post(() =>
        {
            nint front = _foreground?.Foreground() ?? 0;
            if (_window is not { } window || front == window.Handle || (front == _previous && _gameWindow?.Minimised(front) != true)) return;
            TakeFrontBack(evenIfInFront: false);
        }, DispatcherPriority.Input);
    }

    private static readonly TimeSpan FrontWithin = TimeSpan.FromSeconds(2);
    private readonly System.Diagnostics.Stopwatch _openFor = new();

    private void TakeFrontBack(bool evenIfInFront)
    {
        if (!IsOpen || _keepsFront <= 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen || _keepsFront <= 0 || _window is not { } window) return;
            if (!evenIfInFront && _foreground?.Foreground() == window.Handle) return;
            _keepsFront--;
            string before = _foreground?.Describe(_foreground.Foreground()) ?? "?";
            window.Topmost = false;
            window.Topmost = true;
            window.Activate();
            if (_foreground is { } fg && fg.Foreground() != window.Handle) fg.BringToFront(window.Handle);
            _log.Line($"quick menu: another window took the front from the menu (the game under it minimized?): in front was {before}; menu back on top, now {_foreground?.Describe(_foreground.Foreground()) ?? "?"}");
        }, DispatcherPriority.Input);
    }

    /// <summary>How long after the first frame the quick menu warms up: past the start's own work.</summary>
    public static readonly TimeSpan WarmUpAfter = TimeSpan.FromSeconds(4);

    /// <summary>Whether the warm-up has run (tests).</summary>
    public bool WarmedUp { get; private set; }

    /// <summary>Warms up <see cref="WarmUpAfter"/> from now, at idle priority (nothing waits on it).</summary>
    public void WarmUpWhenIdle()
    {
        var wait = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = WarmUpAfter };
        wait.Tick += (_, _) => { wait.Stop(); WarmUp(); };
        wait.Start();
    }

    /// <summary>
    /// The quick menu's first open cost 60 to 80 ms on the interface thread (the navigation
    /// profile's "quick-menu", over its 50 ms budget): its window was made then, and the code of
    /// the model, the rows and the sound ran for the first time. This does that once while nothing
    /// happens: the window is made but never shown, a sample menu
    /// is built in it and taken away, and the sound devices and the volume are read on a worker
    /// (read only). Measured on the desk (4K profile): the first open's own work went from 82 to
    /// 36 to 48 ms, its worst stall from 80 to 41 to 50 ms. Logs what it did and how long it took.
    /// </summary>
    public void WarmUp()
    {
        if (WarmedUp || IsOpen) return;
        WarmedUp = true;
        // In two steps at idle, so neither is a stall of its own: the window, then the rows.
        var took = System.Diagnostics.Stopwatch.StartNew();
        try { Window(); }
        catch (Exception ex) { _log.Warn("quick menu: warm-up failed, the first open makes the window: " + ex.Message); return; }
        double window = took.Elapsed.TotalMilliseconds;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsOpen || _window is null) return;
            var rows = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                _window.Warm(new QuickMenuPanel(SampleQuickMenu.Model(Couch.Core.Brand.AppName, full: true)));
                _log.Line($"quick menu: warmed up (window made in {window:0} ms, not shown; a sample menu built once in {rows.Elapsed.TotalMilliseconds:0} ms)");
            }
            catch (Exception ex) { _log.Warn("quick menu: warm-up of the rows failed, the first open makes them: " + ex.Message); }
        }, DispatcherPriority.ApplicationIdle);
        var audio = _audio;
        var volume = _volume;
        System.Threading.Tasks.Task.Run(() =>
        {
            try { audio?.PlaybackDevices(); volume?.Read(); }
            catch (Exception ex) { _log.Warn("quick menu: warm-up of the sound devices failed: " + ex.Message); }
        });
    }

    /// <summary>
    /// The Sound row, with two or more playback devices: moving the sound makes the device the
    /// default and the communications device (a headset's chat too). Leaving couch mode puts the
    /// desk's devices back from the state, as always. In a dry run the move is only logged.
    /// </summary>
    private SoundOutputChoice? SoundChoice(bool live)
    {
        if (_audio is null) return null;
        Couch.Core.Session.IAudio audio = live ? _audio : new Couch.Core.Session.DryRun.Audio(_audio, _log);
        System.Collections.Generic.IReadOnlyList<Couch.Core.Session.AudioDevice> Devices()
        {
            try { return audio.PlaybackDevices(); }
            catch (Exception ex) { _log.Warn($"quick menu: the sound devices could not be read ({ex.Message})"); return []; }
        }
        var first = Devices();
        if (first.Count < 2) return null;
        // The list just read serves the menu's first ask too (the Sound row's value, built a moment
        // later in this same open); every later ask reads Windows again. One read less per open
        // (3.5 to 15 ms of Core Audio on the interface thread). Only while fresh (FirstRead): a first
        // ask a minute later, from the Sound view, reads again rather than show the open's list.
        var readAt = System.Diagnostics.Stopwatch.StartNew();
        var DevicesOnce = Couch.Core.QuickMenu.FirstRead.Reuse(first, Devices, () => readAt.Elapsed, Couch.Core.QuickMenu.FirstRead.Fresh);
        string? Current()
        {
            try { return audio.DefaultPlaybackId(); }
            catch { return null; }
        }
        bool Choose(string id)
        {
            try
            {
                audio.SetDefault(id);
                audio.SetDefaultCommunications(id);
                return true;
            }
            catch (Exception ex) { _log.Warn($"quick menu: the sound could not be moved ({ex.Message})"); return false; }
        }
        return new SoundOutputChoice(DevicesOnce, Current, Choose);
    }

    /// <summary>How often the open menu asks what plays (a song changing, a pause from the phone); a small message, read by the agent.</summary>
    public static readonly TimeSpan MusicLookEvery = TimeSpan.FromSeconds(2);

    private DispatcherTimer? _musicLook;

    /// <summary>Asks the agent what plays (its answer, NowPlayingStatus, arrives as an agent message); nothing without an agent.</summary>
    private void AskWhatPlays(string? why)
    {
        if (_model is not { IsOpen: true } model || !_host.AgentConnected) { _musicLook?.Stop(); return; }
        _ = _host.SendToAgent(new NowPlayingRequest(why ?? "the quick menu is open", model.Music?.SessionId));
    }

    /// <summary>A controller action while the menu has the focus.</summary>
    public void Handle(NavAction action)
    {
        if (_model is null || _panel is null || !IsOpen) return;
        switch (action)
        {
            // A level (the volume, a speaker) owns Up and Down.
            case NavAction.Up or NavAction.Down or NavAction.Left or NavAction.Right when FocusController.Focused(_panel) is INavActionHandler slider && slider.HandleAction(action):
                break;
            case NavAction.Up or NavAction.Down or NavAction.Left or NavAction.Right:
                if (!_panel.Move(action))
                {
                    if (FocusController.Focused(_panel) is Avalonia.Controls.Control c) Design.Controls.FocusFeedback.Bump(c, action);
                    Design.Controls.CouchSounds.Player.Play(Couch.Core.Design.UiSound.Bump);
                }
                break;
            case NavAction.View or NavAction.Menu:
                PlayBack();
                _model.Close($"{action} tapped");
                break;
            case NavAction.Activate:
                FocusController.Activate(_panel);
                break;
            case NavAction.Back:
                PlayBack();
                _model.Back();
                break;
        }
    }

    private SurroundChannelsChoice SurroundChannels()
    {
        var store = global::Couch.Shell.Pages.Settings.SettingsRoutes.For(_host).Store;
        return new SurroundChannelsChoice(
            () => Couch.Core.Audio.Surround.SurroundNow.Playing is not null,
            () =>
            {
                try { return Couch.Core.Audio.Surround.SurroundAuto.ParseChannelLevels(store.Load().SurroundChannelLevels); }
                catch (Exception ex) { _log.Warn("quick menu: could not read SurroundChannelLevels: " + ex.Message); return new int[6]; }
            },
            (channel, db) =>
            {
                Couch.Core.Audio.Surround.SurroundNow.Playing?.SetChannelLevel(channel, db);
                try
                {
                    var levels = Couch.Core.Audio.Surround.SurroundAuto.ParseChannelLevels(store.Load().SurroundChannelLevels);
                    levels[(int)channel] = db;
                    var vm = new global::Couch.Shell.Pages.Settings.SettingsViewModel(store);
                    if (vm.SetText(nameof(CouchSettings.SurroundChannelLevels), Couch.Core.Audio.Surround.SurroundAuto.Join(levels)) is { } problem)
                        _log.Warn("quick menu: channel volume not saved: " + problem);
                }
                catch (Exception ex) { _log.Warn("quick menu: channel volume not saved: " + ex.Message); }
            });
    }

    private bool ShowsTime()
    {
        try { return global::Couch.Shell.Pages.Settings.SettingsRoutes.For(_host).Store.Load().QuickMenuShowsTime; }
        catch (Exception ex)
        {
            _log.Warn("quick menu: could not read QuickMenuShowsTime, the time stays off: " + ex.Message);
            return false;
        }
    }

    private IRunningGame CurrentGame()
    {
        if (_game is null) return NoRunningGame.Instance;
        var playing = Pages.Home.HomeRoutes.For(_host).Play?.Current;
        if (playing is null || Couch.Core.WebApps.WebAppIds.IsWebApp(playing.Id)) _game.Clear();
        else if (_game.Current?.Id != playing.Id) _game.Track(playing);
        return _game;
    }

    private void OnClosed(string why)
    {
        _musicLook?.Stop();
        if (_window is null) return;
        // The focus goes back once the buttons are let go (below), while the picture leaves.
        if (_panel is { } going)
        {
            Design.Controls.SidePanelMotion.Out(going);
            _leaving?.Dispose();
            _leaving = Design.MotionEnd.Then(going, Design.CouchMotion.CloseTime, () => going.Opacity <= 0, HideWhenGameIsBack);
        }
        else HideWindow();
        Closed?.Invoke();
        WindowAbove.Tell(_host.Frame.CurrentPage, false, "the quick menu closed");
        if (_foreground is null || _previous == 0 || _previous == _window.Handle) return;
        // Maru's own pages forget what is held as they come to the front; a game or an app does not.
        if (_previous == MainHandle) { GiveFocusBack(); return; }
        var wait = new Couch.Core.QuickMenu.FocusHandBack();
        var since = System.Diagnostics.Stopwatch.StartNew();
        _handBack = DispatcherTimer.Run(() =>
        {
            GamepadState pad;
            try { pad = _host.PadNow(); }
            catch (Exception ex) { _log.Warn("quick menu: the controller could not be read: " + ex.Message); pad = GamepadState.None; }
            if (!wait.Ready(pad, since.Elapsed)) return true;
            _handBack = null;
            _log.Line($"quick menu: the buttons are {(pad.Buttons == GamepadButtons.None ? "let go" : "still held (" + pad.Buttons + ")")} {since.ElapsedMilliseconds} ms after it closed; the focus goes back now");
            GiveFocusBack();
            if (_hideAfterHandBack) { _hideAfterHandBack = false; HideWhenGameIsBack(); }
            return false;
        }, TimeSpan.FromMilliseconds(15), DispatcherPriority.Input);
    }

    // The closed menu still has the focus, until the buttons are let go; and its window hides after that.
    private IDisposable? _handBack;
    private bool _hideAfterHandBack;

    private void GiveFocusBack()
    {
        if (_foreground is null) return;
        if (!_foreground.Exists(_previous))
        {
            _log.Line("quick menu: the window that had the focus is gone; leaving the focus where it is");
            return;
        }
        bool back = _foreground.BringToFront(_previous);
        _log.Line($"quick menu: focus back to {_foreground.Describe(_previous)}: {(back ? "done" : "refused")}; now {_foreground.Describe(_foreground.Foreground())}");
        // The window in front is not yet the page listening: what the page itself says, for the log.
        if (Couch.Library.Windows.WindowsWebAppHost.Showing is { } link)
            _ = Task.Run(async () =>
            {
                await Task.Delay(500).ConfigureAwait(false);
                _log.Line($"quick menu: the app's page after the menu: {link.Focus(TimeSpan.FromSeconds(2)) ?? "no answer"}");
            });
    }

    // The panel on its way out: its window hides when this runs.
    private IDisposable? _leaving;

    private void HideWindow()
    {
        _leaving = null;
        if (_window is null || IsOpen) return;
        _window.Topmost = false;
        _window.Hide();
        _window.ClearPanel();
        DropPicture();
    }

    private QuickMenuWindow Window()
    {
        if (_window is not null) return _window;
        _window = new QuickMenuWindow();
        _window.Activated += (_, _) => Activated?.Invoke();
        _window.Deactivated += (_, _) => MenuDeactivated();
        _host.Window.Activated += (_, _) => MainWindowActivated();
        _window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            // The key that opened the menu may still be held: its repeats closed it again (KeyHold).
            bool repeat = KeyHold.Shared.IsRepeat(e.Key);
            if (KeyMap.Map(e.Key, e.KeyModifiers) is not { } action) return;
            if (!repeat || KeyHold.MayRepeat(action, shouldersRepeat: false)) Handle(action);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        _window.AddHandler(InputElement.KeyUpEvent, (_, e) => KeyHold.Shared.Up(e.Key), RoutingStrategies.Tunnel);
        return _window;
    }

    /// <summary>No sound device API on this system: the volume rows say nothing and do nothing.</summary>
    private sealed class NoVolume : ISystemVolume
    {
        public VolumeLevel? Read() => null;
        public void SetLevel(float scalar) { }
        public void SetMuted(bool muted) { }
    }
}

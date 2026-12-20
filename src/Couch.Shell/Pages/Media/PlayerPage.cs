using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Logging;
using Couch.Shell.Design.Controls;
using Couch.Shell.Gallery;
using Couch.Shell.Input;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// Plays one file full screen. Video: mpv drawing into a <see cref="VideoSurface"/> (a native
/// child window, mpv's "wid"). Overlay: <see cref="PlayerOverlayView"/>, drawn by mpv inside the
/// video (<see cref="MpvOverlayPresenter"/>, setting PlayerOverlayInVideo), else in a transparent
/// owned window over the video (<see cref="PlayerOverlayWindow"/>, the old way and the fallback),
/// or inline when there is no video (libmpv missing, capture mode). Every press goes to
/// <see cref="PlayerViewModel"/>; leaving the page, or the shell hiding, saves the resume point.
/// Nothing see-through ever shows. The page is opaque black, drawn by the shell, with the overlay
/// view on it; the
/// video's window is shown only while the film plays (<see cref="VideoShown"/>). Opening, the
/// page (black, the loading state) is on screen until mpv has the file; closing, the video's
/// window is hidden first (the black page with the overlay is already drawn under it, so
/// hiding it shows that, never a hole) and the page goes back a frame later, so the page change
/// runs over the shell's own drawing only. mpv lets go of the window only when the page is gone.
/// </summary>
public sealed class PlayerPage : UserControl, INavActionHandler, Host.IButtonHints, Host.IHidesHintBar, Host.IWindowAboveAware, IRepeatsShoulders
{
    /// <summary>How often the page lets the view model hide the overlay and save checkpoints.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    private readonly MediaShell _shell;
    private readonly PlayerViewModel _vm;

    /// <summary>The library file this player has open, or null once it has closed or failed (the TV's
    /// link asks).</summary>
    public long? OpenFileId => _vm.Phase is PlayerPhase.Closed or PlayerPhase.Failed ? null : _vm.Current.FileId;
    private readonly PlayerOverlayView _overlay;
    private readonly Panel _root = new();
    private VideoSurface? _video;
    private VideoStage? _stage;
    private PlayerOverlayWindow? _overlayWindow;
    private MpvOverlayPresenter? _presenter;
    private Viewbox? _inline;
    private DispatcherTimer? _tick;
    private bool _closedByVm, _detaching, _goingBack;
    private TopLevel? _top;
    private Action? _unrouteToasts;
    private Image? _still;
    private string? _stillPath;

    public PlayerPage(MediaShell shell, PlayRequest request, IImage? stillForCapture = null)
    {
        _shell = shell;
        _vm = new PlayerViewModel(request, shell.Library, shell.Players, shell.Rules, shell.PlayerOptions, shell.UtcNow,
            a => Dispatcher.UIThread.Post(a), shell.Log);
        _vm.SubtitleSize = shell.SubtitleSize();
        _vm.SaveSubtitleSize = shell.SaveSubtitleSize;
        _vm.Preferences = shell.PlayerPreferences();
        _vm.FileMemory = shell.FileMemory;
        _vm.SaveNightMode = shell.SaveNightMode;
        _vm.SaveVoiceBoost = shell.SaveVoiceBoost;
        _vm.SaveUpmixStereo = shell.SaveUpmixStereo;
        _vm.Volume = shell.TvVolume;
        // P8: each file is held paused until the TV's rate matches its frame rate (when
        // MatchRefreshRate is on, in couch mode).
        _vm.RefreshMatch = shell.RefreshMatch;
        // Each stretch of watching is the profile in use's (its Continue and stats).
        if (shell.Watched is { } watched)
        {
            (string Key, DateTime Start)? open = null;
            void Done()
            {
                if (open is { } o) watched(o.Key, o.Start, shell.UtcNow());
                open = null;
            }
            _vm.FileOpened += r =>
            {
                Done();
                string? key = (r.ProfileFilmId ?? r.FilmId) is { } f ? Couch.Core.Profiles.TitleKeys.Film(f) : r.ShowId is { } s ? Couch.Core.Profiles.TitleKeys.Show(s) : null;
                if (key is not null) open = (key, shell.UtcNow());
            };
            _vm.Closed += Done;
        }
        SubtitleServices.Attach(_vm, shell);
        // A server's token for a file streamed from it (Plex), sent as a header, never in the address.
        _vm.RequestHeaders = shell.RequestHeaders;
        _vm.Streams = shell.Streams;
        _vm.Sound += s => CouchSounds.Player.Play(s);

        _vm.Closed += OnClosed;
        _overlay = new PlayerOverlayView(_vm);
        _root.Background = Brushes.Black;
        Content = _root;
        StillForCapture = stillForCapture;
    }

    public PlayerViewModel ViewModel => _vm;

    /// <summary>Capture mode: a picture standing in for the video under the overlay.</summary>
    public IImage? StillForCapture { get; }

    /// <summary>The video's window is on screen only while the film plays (not while it opens, fails
    /// or closes).</summary>
    public static bool VideoShown(PlayerPhase phase) => phase == PlayerPhase.Playing;

    /// <summary>The same, and not while a window of the shell's (the quick menu) is over the film
    /// (<see cref="WindowAbove"/>).</summary>
    public static bool VideoShown(PlayerPhase phase, bool coveredByWindow) => VideoShown(phase) && !coveredByWindow;

    /// <summary>The film's last picture shown by the page while the quick menu is over it, or null
    /// (for tests).</summary>
    internal Image? Still => _still;

    /// <summary>The overlay drawn inside the video, while it is.</summary>
    internal MpvOverlayPresenter? OverlayPresenter => _presenter;

    public bool HandleAction(NavAction action)
    {
        _shell.Trickplay?.NoteInput();
        _shell.Intros?.NoteInput();
        return _vm.Handle(action);
    }

    /// <summary>No hint bar over a film: the player's own overlay says what the buttons do.</summary>
    public System.Collections.Generic.IReadOnlyList<Design.Controls.ButtonHint>? Hints(Avalonia.Input.InputElement? focused) => [];

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_root.Children.Count > 0) return;
        if (StillForCapture is { } still) _root.Children.Add(new Image { Source = still, Stretch = Stretch.UniformToFill });

        bool started = _vm.Start();
        // The processor kept quiet while the film plays (setting QuietPlayback); put back as the page goes.
        if (started && StillForCapture is null) _shell.Quiet?.Begin(_vm.Current.Title);
        // The player missing is the shared error screen (the same one wherever it is met): this
        // page steps aside for it.
        if (!started && _vm.Problem is { Kind: { } kind } && _shell.ShowError is { } showError && StillForCapture is null)
        {
            Dispatcher.UIThread.Post(() => { _shell.GoBack(); showError(kind); });
            return;
        }
        bool video = started && StillForCapture is null && _shell.Window() is not null;
        if (video)
        {
            // Made out of sight: its window exists (mpv draws into it) but shows only once the film
            // plays. Off stage at full size (VideoStage, setting PlayerVideoReadyAtFullSize), else hidden.
            bool fullSize = _vm.Preferences.VideoReadyAtFullSize;
            _video = new VideoSurface { IsVisible = fullSize };
            Control videoHost = _video;
            if (fullSize)
            {
                _stage = new VideoStage { Children = { _video } };
                videoHost = _stage;
                _shell.Log.Line("player page: the video's window waits off stage at full size until the film plays (setting PlayerVideoReadyAtFullSize)");
            }
            else _shell.Log.Line("player page: the video's window is hidden until the film plays (setting PlayerVideoReadyAtFullSize is off)");
            _video.HandleCreated += h => _vm.AttachSurface(h);
            // mpv must let go of the window before it is destroyed (the overlay first).
            _video.HandleDestroying += () => { _presenter?.Dispose(); _vm.Dispose(); };
            if (_vm.Preferences.OverlayInVideo)
            {
                // The overlay view lies on the black page under the video's window: seen as it is
                // while the window is hidden, drawn into the video by mpv while it shows.
                _inline = new Viewbox { Stretch = Stretch.Uniform, Child = _overlay, IsHitTestVisible = false };
                _root.Children.Add(_inline);
                _root.Children.Add(videoHost);
                _overlay.DimInOneStep(); // a fade of the whole picture would reach mpv band by band
                _presenter = new MpvOverlayPresenter(_overlay, _vm, () => _vm.Player, VideoPixels, _shell.PlayerOptions, _shell.Log);
                _presenter.Failed += () => Dispatcher.UIThread.Post(UseOverlayWindow);
            }
            else
            {
                _shell.Log.Line("player overlay: in a window over the video (setting PlayerOverlayInVideo is off)");
                _root.Children.Add(videoHost);
                _overlayWindow = new PlayerOverlayWindow(_shell.Window()!, _overlay);
                Dispatcher.UIThread.Post(() => _overlayWindow?.Attach(), DispatcherPriority.Loaded);
            }
            _vm.Changed += ShowVideoWhenPlaying;
            // The hidden window is made at once (NativeControlHost makes it on attach); should a
            // build ever wait for it to be visible, mpv would never start: shown then, and logged.
            DispatcherTimer.RunOnce(() =>
            {
                if (_detaching || _video is not { IsVisible: false } v || _vm.Player is not null || _vm.Phase != PlayerPhase.Starting) return;
                _shell.Log.Warn("player page: the video's window was not made while hidden; shown so mpv can start");
                v.IsVisible = true;
            }, TimeSpan.FromSeconds(2));
        }
        else
        {
            _root.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = _overlay });
        }

        _tick = new DispatcherTimer(TickInterval, DispatcherPriority.Background, (_, _) =>
        {
            _vm.Tick();
            TellTrickplay();
        });
        _tick.Start();
        _top = TopLevel.GetTopLevel(this);
        if (_top is not null) _top.PropertyChanged += OnTopLevelChanged;

        // Shell toasts while the film plays: drawn in the player's overlay too, since the frame's
        // own toast is in the shell's window, under full-screen video.
        if (video && Host.Sheets.FrameOf(this) is { } frame) _unrouteToasts = RouteToasts(frame, _vm);

        // Scrub thumbnails: the strip of each file opened, made first if it has none yet.
        _vm.FileOpened += FindStrip;
        if (_shell.Trickplay is { } trick) trick.StripReady += OnStripReady;
        FindStrip(_vm.Current);

        // Skip intro for episodes whose chapters mark none: the opening found by its sound.
        _vm.FileOpened += FindIntro;
        if (_shell.Intros is { } intros) intros.Changed += OnIntroChanged;
        FindIntro(_vm.Current);
    }

    private void FindIntro(PlayRequest request)
    {
        if (_shell.Intros is not { } intros || request.IsExtra || request.IsRemote || request.ShowId is null) return;
        _vm.FoundIntro = intros.Found(request.FileId, request.Path);
        if (_vm.FoundIntro is { } found) _shell.Log.Line($"player page: an opening found by its sound at {found} (offered when the file's chapters mark no intro)");
        else intros.Request(request.FileId);
        TellTrickplay();
    }

    private void OnIntroChanged(long fileId)
    {
        if (_detaching || fileId != _vm.Current.FileId) return;
        FindIntro(_vm.Current);
    }

    /// <summary>Every toast the frame shows is drawn by the player too, while a film opens or plays;
    /// the returned action stops it.</summary>
    public static Action RouteToasts(Host.NavigationFrame frame, PlayerViewModel vm)
    {
        void OnToast(string text, Design.Controls.ToastKind kind)
        {
            if (vm.Phase is PlayerPhase.Playing or PlayerPhase.Starting) vm.ShowToast(text, kind);
        }
        frame.ToastShown += OnToast;
        return () => frame.ToastShown -= OnToast;
    }

    /// <summary>What the thumbnail maker needs to know: the film open and whether the player is busy
    /// (every tick).</summary>
    private void TellTrickplay()
    {
        long? open = _vm.Phase is PlayerPhase.Closed or PlayerPhase.Failed ? null : _vm.Current.FileId;
        _shell.Trickplay?.Player(open, _vm.IsBusy);
        _shell.Intros?.Player(open, _vm.IsBusy);
    }

    private void FindStrip(PlayRequest request)
    {
        if (_shell.Trickplay is not { } trick || request.IsExtra || request.IsRemote) return;
        if (trick.Ready(request.FileId, request.Path) is { } index)
            _vm.Strip = new Trickplay.TrickplayStrip(index, trick.Cache.FolderFor(request.FileId), a => Dispatcher.UIThread.Post(a), _shell.Log);
        else trick.Request(request.FileId, request.Path);
        TellTrickplay();
    }

    private void OnStripReady(long fileId)
    {
        if (_detaching || fileId != _vm.Current.FileId || _vm.Strip is not null) return;
        FindStrip(_vm.Current);
    }

    /// <summary>
    /// The quick menu (View) opens or closes over the film. With PlayerPauseForQuickMenu on, the
    /// film pauses, its last picture is shown by the page and the video's window steps out of
    /// sight, so the menu's window is composed over the shell's as anywhere else. Chosen over drawing
    /// the menu into the video: the menu is
    /// its own window with its own focus and input, and a film should pause under a menu anyway.
    /// </summary>
    /// <summary>Pauses a playing film because nobody is watching (the TV went to another app);
    /// logged.</summary>
    public void PauseFor(string why) => _vm.PauseFor(why);

    public void WindowAbove(bool open, string why)
    {
        if (!_vm.Preferences.PauseForWindowAbove)
        {
            if (open) _shell.Log.Line($"player page: {why} over the film as it is (setting PlayerPauseForQuickMenu is off)");
            return;
        }
        if (open)
        {
            if (_video is null) return;
            _vm.WindowAbove(true, why); // a film still loading is covered once it starts (ShowVideoWhenPlaying)
            StillWhenCovered();
        }
        else
        {
            _vm.WindowAbove(false, why);
            _stillAsked = false;
            HideStill();
        }
        ShowVideoWhenPlaying();
    }

    private bool _stillAsked;

    /// <summary>The film's last picture under the menu, asked for once each time a window covers it.</summary>
    private void StillWhenCovered()
    {
        if (!_vm.CoveredByWindow || _stillAsked) return;
        _stillAsked = true;
        ShowStill();
    }

    private void ShowStill()
    {
        if (_vm.Player is not { } player) return;
        _stillPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"maru-player-still-{Environment.ProcessId}.jpg");
        try
        {
            if (!player.SaveFrame(_stillPath) || !System.IO.File.Exists(_stillPath)) { _shell.Log.Warn("player page: no still of the film; the page under the menu is black"); return; }
            using var file = System.IO.File.OpenRead(_stillPath);
            _still ??= new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
            _still.Source = new Avalonia.Media.Imaging.Bitmap(file);
            if (_still.Parent is null) _root.Children.Insert(StillForCapture is null ? 0 : 1, _still);
            _shell.Log.Line("player page: the film's last picture is shown under the menu");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            _shell.Log.Warn($"player page: the film's still could not be shown ({ex.Message}); the page under the menu is black");
        }
    }

    private void HideStill()
    {
        if (_still is null) return;
        _root.Children.Remove(_still);
        (_still.Source as IDisposable)?.Dispose();
        _still.Source = null;
        try { if (_stillPath is not null) System.IO.File.Delete(_stillPath); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { _shell.Log.Warn($"player page: the still could not be removed ({ex.Message})"); }
    }

    /// <summary>Where the video's window is laid out, for the desk check's log.</summary>
    internal string VideoLayout => _video is null ? "no video window"
        : $"video window {(VideoOnScreen ? "in sight" : "out of sight")}, laid out at {_video.Bounds} (visible {_video.IsVisible}/{_video.IsEffectivelyVisible}, measured {_video.IsMeasureValid}, arranged {_video.IsArrangeValid}, desired {_video.DesiredSize}, parent {_video.GetVisualParent()?.GetType().Name})" +
          $"{(_stage is { } s ? $" on a stage at {s.Bounds} (arranged {s.IsArrangeValid}, {s.Children.Count} child)" : "")}, {VideoPixels().Width} x {VideoPixels().Height} pixels";

    /// <summary>The video's window is in sight: on stage (<see cref="VideoStage"/>), or visible when
    /// the setting is off.</summary>
    private bool VideoOnScreen
    {
        get => _stage is { } stage ? stage.OnStage : _video?.IsVisible ?? false;
        set
        {
            if (_stage is { } stage) stage.OnStage = value;
            else if (_video is { } video) video.IsVisible = value;
        }
    }

    /// <summary>The video window's size in pixels (mpv's window: the overlay is drawn at it).</summary>
    private PixelSize VideoPixels()
    {
        if (_video is null || _top is null) return default;
        double scale = _top.RenderScaling;
        return new PixelSize((int)Math.Round(_video.Bounds.Width * scale), (int)Math.Round(_video.Bounds.Height * scale));
    }

    private void ShowVideoWhenPlaying()
    {
        if (_video is null || _goingBack) return;
        StillWhenCovered();
        bool show = VideoShown(_vm.Phase, _vm.CoveredByWindow);
        if (VideoOnScreen == show) return;
        VideoOnScreen = show;
        _shell.Log.Line($"player page: the video's window {(show ? "shown (the film plays)" : _vm.CoveredByWindow ? "out of sight (a window is over the film)" : $"hidden ({_vm.Phase})")}");
        if (show) Couch.Shell.Host.ShellStartup.Trip(Couch.Shell.Host.ShellStartup.FilmOnScreen); // a crossing from Ondol ends here (once)
    }

    /// <summary>mpv would not draw the overlay: the old window over the video instead (logged by the
    /// presenter).</summary>
    private void UseOverlayWindow()
    {
        if (_detaching || _overlayWindow is not null || _shell.Window() is not { } owner) return;
        _presenter?.Dispose();
        _presenter = null;
        if (_inline is not null) { _inline.Child = null; _root.Children.Remove(_inline); _inline = null; }
        _overlayWindow = new PlayerOverlayWindow(owner, _overlay);
        _overlayWindow.Attach();
    }

    /// <summary>
    /// The view model is done (B, the end, the shell hiding): the video's window goes first, so the
    /// black page under it is what shows, and the page goes back once that has been drawn.
    /// </summary>
    private void OnClosed()
    {
        _closedByVm = true;
        if (_detaching) return;
        _goingBack = true;
        if (VideoOnScreen && _top is { IsVisible: true } top)
        {
            VideoOnScreen = false;
            _shell.Log.Line("player page: the video's window hidden; going back after the next frame");
            bool gone = false;
            void Back()
            {
                if (gone || _detaching) return;
                gone = true;
                _shell.GoBack();
            }
            top.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(Back));
            // Should no frame come (the window going away), it goes back anyway.
            DispatcherTimer.RunOnce(Back, TimeSpan.FromMilliseconds(250));
            return;
        }
        VideoOnScreen = false;
        _shell.GoBack();
    }

    // The agent hiding the shell (going back to the desk) stops playback and keeps the resume point.
    private void OnTopLevelChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && e.NewValue is false && _vm.Phase is PlayerPhase.Playing or PlayerPhase.Starting)
        {
            _shell.Log.Line("player page: the shell window was hidden; stopping");
            _vm.Leave();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _detaching = true;
        if (_top is not null) _top.PropertyChanged -= OnTopLevelChanged;
        _unrouteToasts?.Invoke();
        _unrouteToasts = null;
        _vm.FileOpened -= FindStrip;
        if (_shell.Trickplay is { } trick)
        {
            trick.StripReady -= OnStripReady;
            trick.Player(null, false);
        }
        _vm.FileOpened -= FindIntro;
        if (_shell.Intros is { } intros)
        {
            intros.Changed -= OnIntroChanged;
            intros.Player(null, false);
        }
        HideStill();
        _vm.Changed -= ShowVideoWhenPlaying;
        _tick?.Stop();
        _presenter?.Dispose();
        _overlayWindow?.Detach();
        _overlayWindow = null;
        if (!_closedByVm) _vm.Leave();
        _vm.Dispose();
        // P8: the TV's own refresh rate, whichever way the page closed (nothing happens if no film
        // changed it).
        _ = _shell.RefreshMatch?.RestoreAsync("the player closed");
        _shell.Quiet?.End("the player closed");
    }
}

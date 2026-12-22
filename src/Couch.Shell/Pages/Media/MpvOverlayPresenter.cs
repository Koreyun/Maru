using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Couch.Core.Logging;
using Couch.Media.Playback;
using Couch.Shell.Design;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>Draws the overlay view into premultiplied BGRA pixels (tests hand in their own).</summary>
public interface IOverlayCapture
{
    /// <summary>
    /// The view (on its 1920 x 1080 canvas) drawn <paramref name="width"/> x <paramref name="height"/>
    /// pixels, <paramref name="scale"/> pixels a design pixel, rows packed (stride = width * 4),
    /// premultiplied BGRA. Written into <paramref name="reuse"/> when it is big enough. A size
    /// smaller than the view's draws its top left part.
    /// </summary>
    byte[] Capture(Visual view, int width, int height, double scale, byte[]? reuse);
}

/// <summary>Avalonia's own drawing of the view, off screen (RenderTargetBitmap), with its current
/// fades.</summary>
public sealed class AvaloniaOverlayCapture : IOverlayCapture
{
    public byte[] Capture(Visual view, int width, int height, double scale, byte[]? reuse)
    {
        var buffer = reuse is { } r && r.Length >= width * height * 4 ? r : new byte[width * height * 4];
        using var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96 * scale, 96 * scale));
        bitmap.Render(view);
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try { bitmap.CopyPixels(new PixelRect(0, 0, width, height), pin.AddrOfPinnedObject(), buffer.Length, width * 4); }
        finally { pin.Free(); }
        // Skia draws premultiplied BGRA on Windows; anything else is turned into it.
        if (bitmap.Format is { } f && f == PixelFormat.Rgba8888)
            for (int i = 0; i + 3 < buffer.Length; i += 4) (buffer[i], buffer[i + 2]) = (buffer[i + 2], buffer[i]);
        if (bitmap.AlphaFormat == AlphaFormat.Unpremul) OverlayBands.Premultiply(buffer);
        return buffer;
    }
}

/// <summary>
/// The player's overlay drawn by mpv itself, inside the video. The overlay used to be a
/// see-through window owned by the shell window; over a full-screen video Windows hands mpv's
/// swap chain straight to the screen (independent flip, or a hardware plane) and stops
/// compositing other windows over it, so the window was never seen on the TV, while the
/// windowed desk test always composited it. Drawn by mpv (overlay-add), the overlay is part of
/// mpv's own frames, so it shows whatever Windows does with the swap chain, HDR included
/// (mpv draws it as SDR graphics at the reference white, so white stays white, not glaring).
/// The view stays in the page's tree (styled, laid out, its fades running on the shell's clock)
/// where it is never seen; each change is drawn off screen at the video window's pixels and
/// handed to mpv in bands (<see cref="OverlayBands"/>), only the bands that changed. While
/// something moves (a fade, the spinner, a held scrub) it is drawn up to
/// <see cref="PlayerOptions.OverlayFramesPerSecond"/>; still, only on a change (the clock: once a
/// second). The player's panel (Info, Audio, Subtitles, Speed) is a layer of its own, above the
/// rest: a press in it draws and sends the panel alone. Drawn with the rest, each press drew the
/// whole dimmed picture at 4K (33 MB) about ten times over, 40 to 80 ms each on the interface thread,
/// and the panel lagged behind the pad (seen on a TV, 2026-12-15). If mpv refuses the overlay, <see cref="Failed"/> fires once and the page goes back to
/// the window (the PlayerOverlayInVideo setting is the same switch, by hand).
/// </summary>
public sealed class MpvOverlayPresenter : IDisposable
{
    private readonly PlayerOverlayView _view;
    private readonly PlayerViewModel _vm;
    private readonly Func<IPlayer?> _player;
    private readonly Func<PixelSize> _target;
    private readonly IOverlayCapture _capture;
    private readonly PlayerOptions _options;
    private readonly ILogger _log;
    private readonly Layer _rest, _panel;
    private readonly Func<DateTime> _now;
    private readonly DispatcherTimer _timer;

    /// <summary>One part of the view with overlay ids of its own, and the frames it was last drawn as.</summary>
    private sealed class Layer(Visual visual, OverlayBands bands)
    {
        public Visual Visual => visual;
        public OverlayBands Bands => bands;
        public byte[]? Spare, Last;
        public DateTime MoveUntil;
        public int Version = -1;
        /// <summary>Its last drawing was after everything on it had landed, and nothing has changed since.</summary>
        public bool Landed;
    }

    private bool _failed, _disposed, _logged;
    private PixelSize _loggedSize;

    /// <param name="target">The video window's size in pixels (mpv's window: where the overlay is
    /// drawn).</param>
    public MpvOverlayPresenter(PlayerOverlayView view, PlayerViewModel vm, Func<IPlayer?> player, Func<PixelSize> target,
        PlayerOptions options, ILogger log, IOverlayCapture? capture = null, Func<DateTime>? now = null)
    {
        _view = view;
        _vm = vm;
        _player = player;
        _target = target;
        _options = options;
        _log = log;
        _capture = capture ?? new AvaloniaOverlayCapture();
        _now = now ?? (() => DateTime.UtcNow);
        int bands = Math.Clamp(options.OverlayBands, 1, OverlayBands.MaxIds - 1);
        _rest = new Layer(view.RestLayer, new OverlayBands(bands));
        _panel = new Layer(view.PanelLayer, new OverlayBands(1, firstId: bands)); // a higher id: mpv draws it above
        // Below input: a press is always handled before the next overlay frame is drawn.
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1.0 / Math.Clamp(options.OverlayFramesPerSecond, 1, 120)), DispatcherPriority.Background, (_, _) => Frame());
        _view.ContentChanged += Invalidate;
        _log.Line($"player overlay: drawn inside the video by mpv (setting PlayerOverlayInVideo), up to {options.OverlayFramesPerSecond} frames a second while it moves, {bands} bands, drawn at most {options.OverlayMaxRenderHeight} pixels high");
    }

    /// <summary>mpv would not draw the overlay: the page shows it another way (logged once).</summary>
    public event Action? Failed;

    /// <summary>True when any band is on screen in the video.</summary>
    public bool Showing => _rest.Bands.AnyShown || _panel.Bands.AnyShown;

    /// <summary>True while it keeps drawing frames (something moves); false when it waits for a
    /// change.</summary>
    public bool Running => _timer.IsEnabled;

    /// <summary>Frames drawn so far (for tests and the log).</summary>
    public int FramesDrawn { get; private set; }

    /// <summary>The view changed: draw it now, and keep drawing while its fades run.</summary>
    public void Invalidate()
    {
        if (_disposed || _failed) return;
        // Nothing on screen, nothing fading away and nothing to show: a change no one can see,
        // such as the clock moving on a second under the hidden bar. Each one used to draw the
        // whole overlay at the video's size (4K on the TV) about ten times over the next 350 ms,
        // every second of every film.
        if (!_view.HasContent && _rest.Last is null && _panel.Last is null && !_timer.IsEnabled && !Moving) return;
        // The fades run for the Open motion; a frame more makes sure the last one lands. Inside the
        // open panel nothing fades (class "still"): one frame, and one more for what laid out late.
        var now = _now();
        if (_rest.Version != _view.RestVersion)
        {
            _rest.Version = _view.RestVersion;
            _rest.MoveUntil = now + CouchMotion.OpenTime + _timer.Interval * 2;
            _rest.Landed = false;
        }
        if (_panel.Version != _view.PanelVersion || _panelOpen != _view.PanelOpen)
        {
            var until = now + (_panelOpen != _view.PanelOpen ? CouchMotion.OpenTime + _timer.Interval * 2 : _timer.Interval / 2);
            _panel.Version = _view.PanelVersion;
            _panelOpen = _view.PanelOpen;
            if (until > _panel.MoveUntil) _panel.MoveUntil = until;
            _panel.Landed = false;
        }
        Frame();
        if (!_disposed && !_failed && !_timer.IsEnabled) _timer.Start();
    }

    /// <summary>Something on the overlay moves on its own (the spinner while loading, a held
    /// scrub).</summary>
    private bool _panelOpen;
    private bool Moving => _vm.IsLoading || _vm.IsScrubbing;

    /// <summary>Draws one frame and sends mpv the bands that changed. Called by the timer, or by
    /// tests.</summary>
    public void Frame()
    {
        if (_disposed || _failed) return;
        bool restSettled = _now() > _rest.MoveUntil && !Moving, panelSettled = _now() > _panel.MoveUntil;
        bool settled = restSettled && panelSettled;
        var player = _player();
        var size = _target();
        if (!_vm.FileHanded && player is not null)
        {
            // mpv exists but has no file yet: its first start can let a timer tick run inside it
            // (seen on the TV), and the overlay's first frame (0.5 to 0.8 s) then went before the
            // file. The file first; the opening changes the view, which starts this again.
            return;
        }
        if (player is null || size.Width <= 0 || size.Height <= 0)
        {
            // No mpv yet (its window is being made) or any more: the file opening changes the view,
            // which starts this again.
            if (settled) _timer.Stop();
            return;
        }
        if (settled && !_view.HasContent)
        {
            // Nothing on screen and the fade has finished: take every band away and wait.
            foreach (var layer in new[] { _rest, _panel })
            {
                Apply(player, layer.Bands.Clear());
                layer.Last = null;
                layer.Landed = true;
            }
            _timer.Stop();
            if (_logged) _log.Line("player overlay: hidden");
            _logged = false;
            return;
        }

        // The 1920 x 1080 canvas fitted into the window as the Viewbox would (centred, uniform),
        // drawn at the window's pixels up to the render cap; mpv scales the rest.
        double fit = Math.Min(size.Width / T.ReferenceWidth, size.Height / T.ReferenceHeight);
        double draw = Math.Min(fit, _options.OverlayMaxRenderHeight / T.ReferenceHeight);
        int w = Math.Max(1, (int)Math.Round(T.ReferenceWidth * draw)), h = Math.Max(1, (int)Math.Round(T.ReferenceHeight * draw));
        int x = (int)Math.Round((size.Width - T.ReferenceWidth * fit) / 2), y = (int)Math.Round((size.Height - T.ReferenceHeight * fit) / 2);

        var watch = Stopwatch.StartNew();
        if (_loggedSize != size) _rest.Landed = _panel.Landed = false; // another window size: everything again
        bool changed = false;
        if (!_rest.Landed)
        {
            if (!Draw(player, _rest, w, h, x, y, draw, fit / draw, ref changed)) return;
            _rest.Landed = restSettled && !changed;
        }
        if (!_panel.Landed)
        {
            bool panelChanged = false;
            if (!_view.PanelOpen && (panelSettled || _panel.Last is null))
            {
                if (!Apply(player, _panel.Bands.Clear())) return;
                _panel.Last = null;
                _panel.Landed = true;
            }
            else
            {
                // Only the foot of the picture, from as high as the menu reaches down to its cards' shadow.
                double room = T.Size.PlayerMenuRoom;
                int ph = (int)Math.Ceiling(Math.Min(room, _view.PanelView.Bounds.Bottom + T.Focus.GlowRoomBottom) * draw);
                int down = y + (int)Math.Round((T.ReferenceHeight - room) * fit);
                if (ph > 0 && !Draw(player, _panel, w, ph, x, down, draw, fit / draw, ref panelChanged)) return;
                _panel.Landed = panelSettled && !panelChanged;
            }
            changed |= panelChanged;
        }
        // The drawing came back empty while there is something to show and nothing is fading:
        // the off-screen drawing does not work here, so the window shows the overlay instead.
        if (settled && _view.HasContent && !Showing)
        {
            Fail("the overlay's off-screen drawing came back empty");
            return;
        }

        if (Showing && (!_logged || _loggedSize != size))
        {
            _log.Line($"player overlay: shown in the video ({size.Width} x {size.Height} window, drawn {w} x {h} at {x},{y}, frame drawn in {watch.ElapsedMilliseconds} ms)");
            _logged = true;
            _loggedSize = size;
        }
        if (settled && _rest.Landed && _panel.Landed) _timer.Stop();
    }

    /// <summary>Draws a layer and sends mpv what changed on it; false when the overlay has failed.</summary>
    private bool Draw(IPlayer player, Layer layer, int w, int h, int x, int y, double draw, double scale, ref bool changed)
    {
        byte[] frame;
        try { frame = _capture.Capture(layer.Visual, w, h, draw, layer.Spare); }
        catch (Exception ex)
        {
            Fail($"the overlay could not be drawn off screen ({ex.GetType().Name}: {ex.Message})");
            return false;
        }
        var updates = layer.Bands.Update(frame, w, h, x, y, scale);
        // The frame just drawn is now the one compared against; the one before is free to draw into.
        layer.Spare = layer.Last;
        layer.Last = frame;
        FramesDrawn++;
        changed = updates.Count > 0;
        return Apply(player, updates);
    }

    private bool Apply(IPlayer player, System.Collections.Generic.IReadOnlyList<OverlayBandUpdate> updates)
    {
        foreach (var u in updates)
        {
            if (u.Change == OverlayBandChange.Remove) { player.RemoveOverlay(u.Id); continue; }
            if (!player.ShowOverlay(u.Id, u.Image!))
            {
                Fail($"mpv did not take overlay {u.Id}");
                return false;
            }
        }
        return true;
    }

    private void Fail(string why)
    {
        if (_failed) return;
        _failed = true;
        _timer.Stop();
        _log.Warn($"player overlay: {why}; falling back to the window over the video (setting PlayerOverlayInVideo off does the same)");
        if (_player() is { } p) foreach (var id in _rest.Bands.Ids.Concat(_panel.Bands.Ids)) p.RemoveOverlay(id);
        Failed?.Invoke();
    }

    /// <summary>Stops drawing and takes the overlay out of the video (before mpv goes).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _view.ContentChanged -= Invalidate;
        _timer.Stop();
        if (_player() is { } p) { Apply(p, _rest.Bands.Clear()); Apply(p, _panel.Bands.Clear()); }
        _disposed = true;
    }
}

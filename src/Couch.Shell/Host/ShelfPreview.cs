using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Couch.Core.Logging;
using Couch.Core.Previews;
using Couch.Media.Previews;
using Couch.Shell.Design.Controls;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>Something on the shelf that may have a preview: its key ("steam:1145360", "film:42") and how to find its file.</summary>
public sealed record PreviewSubject(string Key, Func<CancellationToken, Task<string?>> Clip);

/// <summary>
/// One shelf's ambient preview, by Core's PreviewRule: once
/// focus has rested on an item for Preview.Settle it finds the item's trailer (off the interface
/// thread), plays it in its own small source (a second mpv, rendered in software at Preview's
/// frame size), and lays the frames over the shelf's still art, darkened and under the scrims.
/// Any press, a move, a menu, the screensaver or the shelf going compact stops it at once: the
/// picture goes in the same frame, the source is closed on a worker. Frames are copied on the
/// interface thread at Background priority, behind input and layout, one at a time; when the
/// thread is busy they are dropped, never queued. Logged: start (with how long finding and
/// starting took), stop and why, and the frames shown.
/// </summary>
public sealed class ShelfPreview
{
    /// <summary>While a preview plays, the rules are looked at again this often (a menu or the screensaver coming up stops it).</summary>
    public static readonly TimeSpan PlayingCheck = TimeSpan.FromMilliseconds(500);

    private readonly TopShelf _shelf;
    private readonly Func<TopShelf, PreviewWhere> _where;
    private readonly Func<IPreviewSource> _sources;
    private readonly Func<bool> _sound;
    private readonly ILogger _log;
    private readonly Func<TimeSpan> _now;
    private readonly PreviewRule _rule;
    private readonly DispatcherTimer? _timer;
    private PreviewSubject? _subject;
    private CancellationTokenSource? _fetch;
    private IPreviewSource? _source;
    private WriteableBitmap? _bitmap;
    private int _framePosted;
    private long _startedAt;
    private readonly bool _startInline;

    public ShelfPreview(TopShelf shelf, Func<TopShelf, PreviewWhere> where, Func<IPreviewSource> sources, Func<bool> sound, ILogger log,
        Func<TimeSpan>? now = null, bool timer = true, TimeSpan? settle = null, bool startInline = false)
    {
        _startInline = startInline;
        _shelf = shelf;
        _where = where;
        _sources = sources;
        _sound = sound;
        _log = log;
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed);
        _rule = new PreviewRule(settle);
        if (timer)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background);
            _timer.Tick += (_, _) => Tick();
        }
        // The shelf left the screen (another page, the shell closing): stop at once, and arm nothing
        // until it is back. Every press reaches every shelf not yet collected,
        // and a timer armed for a page that is gone kept it, its tiles and its pictures alive for good:
        // the soak's managed heap grew 430 MB a round.
        _attached = Avalonia.Controls.TopLevel.GetTopLevel(shelf) is not null;
        shelf.AttachedToVisualTree += (_, _) => _attached = true;
        shelf.DetachedFromVisualTree += (_, _) => OnScreen(false);
    }

    /// <summary>The shelf left the screen or came back, also when its page only hides under another (IStaysUnder).</summary>
    public void OnScreen(bool on)
    {
        _attached = on;
        if (!on) { _timer?.Stop(); Stop("the shelf left the screen"); }
    }

    /// <summary>The item focus rests on.</summary>
    public string? Focused => _subject?.Key;

    /// <summary>Its trailer is being found or started.</summary>
    public bool Fetching => _fetch is not null && _source is null;

    /// <summary>A preview is playing (frames may not have come yet).</summary>
    public bool Playing => _source is not null;

    /// <summary>Frames shown on the shelf since the last start (tests and the profile).</summary>
    public int FramesShown { get; private set; }

    /// <summary>Changes land at once (screenshots).</summary>
    public bool Instant { get; set; }

    /// <summary>Focus came to an item: any preview stops now and the wait starts again.</summary>
    public void Focus(PreviewSubject? subject)
    {
        if (subject?.Key == _subject?.Key && subject is not null && (Playing || Fetching)) return;
        _subject = subject;
        if (_rule.Focus(subject?.Key, _now()) || Playing || Fetching) Stop("focus moved");
        Arm();
    }

    /// <summary>Any press: the preview stops now (the next press must never wait for it) and comes back after a new settle.</summary>
    public void Pressed()
    {
        bool stop = _rule.Pressed(_now());
        if (stop || Playing || Fetching) Stop("a press");
        Arm();
    }

    /// <summary>The timer's turn (tests call it with their clock).</summary>
    public void Tick()
    {
        _timer?.Stop();
        switch (_rule.Tick(_now(), _where(_shelf)))
        {
            case PreviewStep.Start when _subject is { } subject:
                _ = Begin(subject);
                break;
            case PreviewStep.Stop:
                Stop(_where(_shelf).Why);
                break;
        }
        Arm();
    }

    private bool _attached;

    private void Arm()
    {
        if (_timer is null) return;
        if (!_attached) { _timer.Stop(); return; }
        _timer.Stop();
        TimeSpan? due = _rule.Active ? _now() + PlayingCheck : _rule.DueAt;
        if (due is not { } at) return;
        var wait = at - _now();
        _timer.Interval = wait > TimeSpan.FromMilliseconds(1) ? wait : TimeSpan.FromMilliseconds(1);
        _timer.Start();
    }

    private async Task Begin(PreviewSubject subject)
    {
        var fetch = _fetch = new CancellationTokenSource();
        _startedAt = Stopwatch.GetTimestamp();
        string? clip;
        try { clip = await subject.Clip(fetch.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            _log.Warn($"preview: finding {subject.Key}'s trailer failed: {ex.Message}");
            clip = null;
        }
        // Moved on, pressed, or stopped meanwhile: nothing starts.
        if (fetch.IsCancellationRequested || !ReferenceEquals(_fetch, fetch) || _subject?.Key != subject.Key) return;
        if (clip is null)
        {
            _fetch = null;
            _rule.NoPreview(subject.Key);
            _log.Line($"preview: {subject.Key} has no trailer; not asked again this session");
            return;
        }
        IPreviewSource? made = null;
        IPreviewSource source;
        try
        {
            source = made = _sources();
            source.FrameReady += () => FrameReady(source);
            bool sound = _sound();
            // mpv takes a moment to load: on a worker, never the interface thread (tests start their pretend source in place).
            if (_startInline) source.Start(clip, sound);
            else await Task.Run(() => source.Start(clip, sound), fetch.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A source that failed to start still holds its mpv core and pinned frame buffer.
            if (made is not null) Close(made);
            _fetch = null;
            _rule.NoPreview(subject.Key);
            _log.Warn($"preview: {subject.Key}'s trailer could not be played ({ex.GetType().Name}: {ex.Message}); not asked again this session");
            return;
        }
        catch (OperationCanceledException) { if (made is not null) Close(made); return; }
        if (fetch.IsCancellationRequested || !ReferenceEquals(_fetch, fetch))
        {
            Close(source);
            return;
        }
        _source = source;
        _bitmap = new WriteableBitmap(new PixelSize(source.Width, source.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        FramesShown = 0;
        _log.Line($"preview: {subject.Key} starts after focus rested {_rule.Settle.TotalSeconds:0} s; found and started in {Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds:0} ms");
    }

    private void FrameReady(IPreviewSource source)
    {
        // One copy waiting on the interface thread at a time; the rest are dropped by the source.
        if (Interlocked.Exchange(ref _framePosted, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _framePosted, 0);
            if (!ReferenceEquals(_source, source) || _bitmap is not { } bitmap) return;
            using (var target = bitmap.Lock())
                if (!source.CopyFrame(target.Address, target.RowBytes)) return;
            if (FramesShown++ == 0) _shelf.ShowPreview(bitmap, animate: !Instant);
            else _shelf.PreviewFrameChanged();
        }, DispatcherPriority.Background);
    }

    private void Close(IPreviewSource source)
    {
        if (_startInline) source.Dispose();
        else _ = Task.Run(source.Dispose);
    }

    /// <summary>Stops now: the picture goes in this frame; the source closes on a worker. Logged with why.</summary>
    public void Stop(string why)
    {
        bool was = Playing || Fetching;
        _fetch?.Cancel();
        _fetch = null;
        _shelf.HidePreview();
        if (_source is { } source)
        {
            _source = null;
            var (made, taken) = source.Counts;
            _log.Line($"preview: stopped ({why}); {taken} of {made} frames shown");
            Close(source);
        }
        else if (was) _log.Line($"preview: not started ({why})");
        _bitmap = null;
        _timer?.Stop();
    }
}

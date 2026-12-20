using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>
/// The first visit to a tab made ready while nothing happens (setting ShellWarmTabs). The first time
/// the Games and Watch pages were drawn, the graphics card met their shadows, lamps and covers for
/// the first time: one frame of 35 to 45 ms, then the covers' own, where a second visit took 9. Once
/// Home has been still for <see cref="Rest"/>, each page is built once, drawn under Home behind a
/// sheet of the window's own colour (NavigationFrame.DrawUnder: never seen, never focused) and taken
/// away. Its covers are decoded and on the graphics card by then. One page per rest, each at most
/// once a run; any press puts the next one off, and takes away one being drawn.
/// </summary>
public sealed class TabWarmUp
{
    /// <summary>How long nobody has pressed anything before a page is made.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromSeconds(1.2);

    /// <summary>The longest a page stays under Home waiting for its covers.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(1.5);

    private const int Tries = 10;

    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(200);

    private readonly NavigationFrame _frame;
    private readonly Func<string, Control?> _make;
    private readonly Func<bool> _still;
    private readonly Func<bool> _loading;
    private readonly ILogger _log;
    private readonly Func<TimeSpan> _now;
    private readonly Queue<string> _routes;
    private DispatcherTimer? _timer;
    private TimeSpan _pressed, _shownAt;
    private IDisposable? _under;
    private int _notYet;

    /// <param name="make">The tab's page, or null when it cannot be made yet (the media library not open) or is not for this profile.</param>
    /// <param name="still">Home is on screen, in front, with nothing open over it and no game running.</param>
    /// <param name="loading">Covers are still being decoded or handed over.</param>
    public TabWarmUp(NavigationFrame frame, IEnumerable<string> routes, Func<string, Control?> make, Func<bool> still, Func<bool> loading, ILogger log, Func<TimeSpan>? now = null)
    {
        _frame = frame;
        _routes = new(routes);
        _make = make;
        _still = still;
        _loading = loading;
        _log = log;
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed);
        _pressed = _now();
    }

    /// <summary>Tabs not made ready yet (tests).</summary>
    public int Left => _routes.Count;

    /// <summary>A page is being drawn under Home now (tests).</summary>
    public bool Drawing => _under is not null;

    public void Start()
    {
        _timer = new DispatcherTimer(Look, DispatcherPriority.ApplicationIdle, (_, _) => Turn());
        _timer.Start();
    }

    /// <summary>Somebody pressed something: they go first.</summary>
    public void Pressed()
    {
        _pressed = _now();
        TakeAway();
    }

    private void TakeAway()
    {
        _under?.Dispose();
        _under = null;
    }

    /// <summary>The timer's turn (tests call it with their own clock).</summary>
    public void Turn()
    {
        if (_under is not null)
        {
            // At least one look's worth of frames, then until the covers are in, or long enough.
            var shown = _now() - _shownAt;
            if (_still() && (shown < Look || (_loading() && shown < Longest))) return;
            TakeAway();
            _pressed = _now() - Rest / 2; // the next page after half a rest more
            return;
        }
        if (_routes.Count == 0) { _timer?.Stop(); return; }
        if (!_still()) { _pressed = _now(); return; }
        if (_now() - _pressed < Rest) return;
        string route = _routes.Peek();
        var took = Stopwatch.StartNew();
        try
        {
            if (_make(route) is not { } page)
            {
                // Not yet: after the others, another rest. Not at all (a profile without it): left after a few.
                _routes.Dequeue();
                if (++_notYet <= Tries) _routes.Enqueue(route);
                _pressed = _now();
                return;
            }
            _routes.Dequeue();
            _under = _frame.DrawUnder(page);
            _shownAt = _now();
            _log.Line($"shell: {route} made ready under Home in {took.ElapsedMilliseconds} ms (setting ShellWarmTabs)");
        }
        catch (Exception ex)
        {
            _routes.Clear();
            _log.Warn($"shell: {route} could not be made ready ahead; it is made when it opens: {ex.Message}");
        }
    }
}

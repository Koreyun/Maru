using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using Couch.Core.Logging;
using Couch.Shell.Input;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>
/// The tabs' pages made before anyone presses LB or RB (setting ShellWarmTabs). Making a tab's page,
/// styling its few hundred controls and laying them out held the interface thread 50 to 150 ms on
/// every switch. Now that work is done while nothing happens: once nobody has pressed anything for
/// <see cref="Rest"/>, each tab without a page gets a fresh one, one step a turn (made, then laid out
/// and drawn once behind a sheet of the window's own colour, then hidden, asleep), and a switch only
/// uncovers it (PageLayers.PutAside, KeptPage).
///
/// A tab still opens as it always has, at its start: a page someone did something on is let go when it
/// is left, and a new one is made. One that was only passed by is kept as it is. A page made from
/// something that changed since (the library, the settings, the profile: the stamp) is let go too.
/// While a game runs there are none: the memory is the game's.
/// </summary>
public sealed class ReadyTabs
{
    /// <summary>How long nobody has pressed anything before a page is made.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromSeconds(1.2);

    /// <summary>The longest a page is drawn unseen, waiting for its covers.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(1.5);

    private const int Tries = 10;

    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(200);

    private sealed record Made(Control Page, object? Stamp);

    private readonly NavigationFrame _frame;
    private readonly IReadOnlyList<string> _routes;
    private readonly Func<string, Control?> _make;
    private readonly Func<string, object?> _stamp;
    private readonly Func<bool> _still;
    private readonly Func<bool> _loading;
    private readonly Func<bool> _away;
    private readonly ILogger _log;
    private readonly Func<TimeSpan> _now;
    private readonly Dictionary<string, Made> _ready = [];
    private readonly Dictionary<string, int> _notYet = [];
    // Pages of a tab that are or were on show, with what they were made from; and the ones nobody touched.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Shown> _shown = new();
    private DispatcherTimer? _timer;
    private TimeSpan _pressed, _drawnAt;
    private bool _leftovers;
    private (string Route, Control Page, object? Stamp, bool Drawn)? _making;

    private sealed class Shown(string route, object? stamp)
    {
        public string Route => route;
        public object? Stamp => stamp;
        public bool Touched;
    }

    /// <param name="make">The tab's page, or null when it cannot be made yet (the media library not open) or is not for this profile.</param>
    /// <param name="stamp">What the tab's page is made from; a page with another one is not used.</param>
    /// <param name="still">The window is in front with nothing open over the page and nothing playing.</param>
    /// <param name="loading">Covers are still being decoded or handed over.</param>
    /// <param name="away">A game runs or the window is hidden: every page kept ready is let go.</param>
    public ReadyTabs(NavigationFrame frame, IReadOnlyList<string> routes, Func<string, Control?> make, Func<string, object?> stamp,
        Func<bool> still, Func<bool> loading, Func<bool> away, ILogger log, Func<TimeSpan>? now = null)
    {
        _frame = frame;
        _routes = routes;
        _make = make;
        _stamp = stamp;
        _still = still;
        _loading = loading;
        _away = away;
        _log = log;
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed);
        _pressed = _now();
        frame.Layers.KeepAside = Keep;
    }

    /// <summary>The tabs with a page ready now (tests, the profile).</summary>
    public IReadOnlyCollection<string> Ready => _ready.Keys;

    /// <summary>Every tab that can have one has its page (the profile waits for it).</summary>
    public bool Done => _making is null && Next() is null;

    /// <summary>A page is being made or drawn now (tests).</summary>
    public bool Making => _making is not null;

    public void Start()
    {
        _timer = new DispatcherTimer(Look, DispatcherPriority.ApplicationIdle, (_, _) => Turn());
        _timer.Start();
    }

    /// <summary>
    /// The tab's page if one is ready and still right, else null: it is made as it opens. It is on show
    /// from now on.
    /// </summary>
    public Control? Take(string route)
    {
        if (!_ready.Remove(route, out var made))
        {
            // Made but not laid out yet: that much is done.
            if (_making is not { Drawn: false } m || m.Route != route) return null;
            _making = null;
            return Equals(m.Stamp, _stamp(route)) ? m.Page : null;
        }
        if (!Equals(made.Stamp, _stamp(route)))
        {
            Drop(made.Page, route, "what it shows has changed");
            return null;
        }
        return made.Page;
    }

    /// <summary>A tab's page is about to be shown, ready or made just now: it is remembered, so it can be kept if nobody touches it.</summary>
    public void Showing(string route, Control page)
    {
        if (!_routes.Contains(route)) return;
        _shown.Remove(page);
        _shown.Add(page, new Shown(route, _stamp(route)));
    }

    /// <summary>A press is about to be handled on <paramref name="page"/>: anything but leaving it changes it.</summary>
    public void Pressed(Control? page, NavAction? action)
    {
        _pressed = _now();
        foreach (var route in _notYet.Where(n => n.Value != int.MaxValue).Select(n => n.Key).ToList()) _notYet.Remove(route); // asked for again
        // One being drawn goes on being ready, only unseen: its frames are the press's now.
        if (_making is { Drawn: true } m) Finish(m.Route, m.Page, m.Stamp);
        if (action is not (NavAction.PreviousTab or NavAction.NextTab or NavAction.Back) && page is not null && _shown.TryGetValue(page, out var shown)) shown.Touched = true;
        _timer?.Start();
    }

    /// <summary>Asked as a tab's page leaves: true keeps it as the tab's ready page.</summary>
    private bool Keep(Control page)
    {
        if (!_shown.TryGetValue(page, out var shown) || shown.Touched || _ready.ContainsKey(shown.Route) || _away()) return false;
        _ready[shown.Route] = new Made(page, shown.Stamp);
        return true;
    }

    private void Drop(Control page, string route, string why)
    {
        _frame.Layers.DropAside(page);
        _log.Line($"shell: the {route} page made ready is let go: {why}");
    }

    private void Finish(string route, Control page, object? stamp)
    {
        _making = null;
        _frame.Layers.HideAside(page);
        _ready[route] = new Made(page, stamp);
    }

    /// <summary>The next tab without a page: not one that is open (it gets one when it is left).</summary>
    private string? Next()
    {
        var open = _frame.Pages.All.Select(p => _shown.TryGetValue(p, out var s) ? s.Route : null).ToList();
        return _routes.Where(r => !_ready.ContainsKey(r) && _notYet.GetValueOrDefault(r) < Tries && !open.Contains(r))
            .OrderBy(r => _notYet.GetValueOrDefault(r)).FirstOrDefault();
    }

    /// <summary>The timer's turn (tests call it with their own clock).</summary>
    public void Turn()
    {
        if (_away())
        {
            if (_making is { Drawn: true } half) _ready[half.Route] = new Made(half.Page, half.Stamp);
            _making = null;
            foreach (var (route, made) in _ready.ToList()) Drop(made.Page, route, "a game has the PC, or the window is hidden");
            _ready.Clear();
            _timer?.Stop(); // the next press starts it again
            return;
        }
        if (_making is { } m)
        {
            if (!m.Drawn)
            {
                if (!_still() || _now() - _pressed < Rest) return; // made, waiting for a quiet moment to be laid out
                var took = Stopwatch.StartNew();
                _frame.Layers.PutAside(m.Page);
                _drawnAt = _now();
                _making = m with { Drawn = true };
                Dispatcher.UIThread.Post(() => _log.Line($"shell: {m.Route} made ready, laid out by {took.ElapsedMilliseconds} ms (setting ShellWarmTabs)"), DispatcherPriority.Background);
                return;
            }
            // At least one look's worth of frames, then until the covers are in, or long enough.
            var drawn = _now() - _drawnAt;
            if (_still() && (drawn < Look || (_loading() && drawn < Longest))) return;
            Finish(m.Route, m.Page, m.Stamp);
            return;
        }
        if (!_still()) { _pressed = _now(); return; }
        if (_now() - _pressed < Rest) return;
        foreach (var (route, made) in _ready.ToList())
            if (!Equals(made.Stamp, _stamp(route)))
            {
                _ready.Remove(route);
                Drop(made.Page, route, "what it shows has changed");
                return; // one step a turn
            }
        if (Next() is not { } next)
        {
            _timer?.Stop();
            // What making them left behind is collected now, while nothing moves: it was due anyway,
            // and held the next page that opened for 10 ms.
            if (_leftovers) GC.Collect(1, GCCollectionMode.Forced, blocking: true);
            _leftovers = false;
            return;
        }
        try
        {
            var stamp = _stamp(next);
            if (_make(next) is not { } page)
            {
                // Not yet: after the others, another rest. Not at all (a profile without it): left after a few.
                _notYet[next] = _notYet.GetValueOrDefault(next) + 1;
                _pressed = _now();
                return;
            }
            _making = (next, page, stamp, false);
            _leftovers = true;
        }
        catch (Exception ex)
        {
            _notYet[next] = int.MaxValue;
            _log.Warn($"shell: {next} could not be made ready ahead; it is made when it opens: {ex.Message}");
        }
    }
}

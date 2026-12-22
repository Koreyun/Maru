using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>A game's own page, as what a cover opens (<see cref="ReadyPage.OpensProperty"/>).</summary>
public sealed record OpenGame(string GameId);

/// <summary>
/// The page of the cover the cursor rests on, made before A is pressed (setting ShellWarmPage; the owner,
/// 2026-12-22). Once nobody has pressed anything for <see cref="Rest"/>, the page that cover opens is
/// made, laid out and drawn once where nobody sees it, a step a turn, as the tabs are (ReadyTabs), and
/// A only uncovers it. While moving along the covers nothing is made.
///
/// One page at most. It is let go when another cover's is wanted, when something it shows changed (the
/// stamp), after anything was done over the page (a sheet, the quick menu: a mark or a rating may have
/// changed), when it is older than <see cref="Longest"/> ("2 hours ago", "Ends at"), and while a game
/// has the PC or the window is hidden.
/// </summary>
public sealed class ReadyPage
{
    /// <summary>What a cover or button opens when pressed: an <see cref="OpenGame"/>, or a film's or show's target. Null: nothing worth making ahead.</summary>
    public static readonly AttachedProperty<object?> OpensProperty = AvaloniaProperty.RegisterAttached<ReadyPage, Control, object?>("Opens");

    public static void SetOpens(Control control, object? opens) => control.SetValue(OpensProperty, opens);
    public static object? GetOpens(Control control) => control.GetValue(OpensProperty);

    /// <summary>How long nobody has pressed anything before the page is made: the row's glide (Motion.Scroll) has ended.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromMilliseconds(400);

    /// <summary>How long a page made ahead may still be used.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(100);

    private enum Step { Made, Drawing, Ready }

    private sealed record Held(object Opens, Control Page, object? Stamp, TimeSpan At, Step Step);

    private readonly NavigationFrame _frame;
    private readonly Func<object, Control?> _make;
    private readonly Func<object, object?> _stamp;
    private readonly Func<bool> _still, _loading, _away;
    private readonly ILogger _log;
    private readonly Func<TimeSpan> _now;
    private DispatcherTimer? _timer;
    private TimeSpan _pressed, _drawnAt;
    private Held? _held;
    private object? _failed;

    /// <param name="make">The page for what a cover opens, or null when it cannot be made.</param>
    /// <param name="stamp">What that page is made from; one with another stamp is not used.</param>
    /// <param name="still">The window is in front with nothing open over the page and nothing playing.</param>
    /// <param name="loading">Pictures are still being decoded or handed over.</param>
    /// <param name="away">A game runs or the window is hidden.</param>
    public ReadyPage(NavigationFrame frame, Func<object, Control?> make, Func<object, object?> stamp,
        Func<bool> still, Func<bool> loading, Func<bool> away, ILogger log, Func<TimeSpan>? now = null)
    {
        (_frame, _make, _stamp, _still, _loading, _away, _log) = (frame, make, stamp, still, loading, away, log);
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed);
        _pressed = _now();
    }

    /// <summary>What the page made ahead is for, once it only has to be uncovered (tests, the profile).</summary>
    public object? Ready => _held is { Step: Step.Ready } h ? h.Opens : null;

    public void Start()
    {
        _timer = new DispatcherTimer(Look, DispatcherPriority.ApplicationIdle, (_, _) => Turn());
        _timer.Start();
    }

    /// <summary>A press is about to be handled.</summary>
    public void Pressed()
    {
        _pressed = _now();
        _failed = null;
        // Its frames are the press's now: it goes on being ready, only unseen.
        if (_held is { Step: Step.Drawing }) Finish();
        // A press on something over the page may change what the page says.
        if (_held is not null && !_still()) Drop("something was open over the page");
        _timer?.Start();
    }

    /// <summary>The page for this if it was made ahead and is still right; else null, and it is made as it opens.</summary>
    public Control? Take(object opens)
    {
        if (_held is not { } h || !Equals(h.Opens, opens)) return null;
        if (!Right(h)) { Drop("what it shows has changed"); return null; }
        _held = null;
        return h.Page;
    }

    private bool Right(Held h) => _now() - h.At < Longest && Equals(h.Stamp, _stamp(h.Opens));

    private void Drop(string why)
    {
        if (_held is not { } h) return;
        _held = null;
        _frame.Layers.DropAside(h.Page);
        _log.Debug("{Line:l}", $"shell: the page made ready for {h.Opens} is let go: {why}");
    }

    private void Finish()
    {
        _frame.Layers.HideAside(_held!.Page);
        _held = _held with { Step = Step.Ready };
    }

    /// <summary>What the control with the cursor on the page in front opens.</summary>
    private object? Wanted()
    {
        if (_frame.CurrentPage is not { } page || TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement() is not Control focused
            || !page.IsVisualAncestorOf(focused)) return null;
        return GetOpens(focused);
    }

    /// <summary>The timer's turn (tests call it with their own clock): one step, so a press never waits for more than one.</summary>
    public void Turn()
    {
        if (_away())
        {
            Drop("a game has the PC, or the window is hidden");
            _timer?.Stop(); // the next press starts it again
            return;
        }
        if (_held is { Step: Step.Drawing })
        {
            var drawn = _now() - _drawnAt;
            if (_still() && (drawn < Look || (_loading() && drawn < ReadyTabs.Longest))) return;
            Finish();
            return;
        }
        if (_now() - _pressed < Rest) return;
        // On something that opens no page the one made is kept: the cursor may only have gone to the buttons.
        if (!_still() || Wanted() is not { } wanted || Equals(wanted, _failed)) { _timer?.Stop(); return; }
        if (_held is { } h)
        {
            if (!Equals(h.Opens, wanted)) Drop("the cursor rests on something else");
            else if (h.Step == Step.Made)
            {
                var took = Stopwatch.StartNew();
                _frame.Layers.PutAside(h.Page);
                _drawnAt = _now();
                _held = h with { Step = Step.Drawing };
                Dispatcher.UIThread.Post(() => _log.Debug("{Line:l}", $"shell: the page for {wanted} made ready, laid out by {took.ElapsedMilliseconds} ms (setting ShellWarmPage)"), DispatcherPriority.Background);
            }
            else if (!Right(h) && _now() - h.At < Longest) Drop("what it shows has changed");
            else _timer?.Stop(); // ready; one grown old is made again when it opens, not over and over at rest
            return;
        }
        try
        {
            var stamp = _stamp(wanted);
            if (_make(wanted) is { } page) _held = new Held(wanted, page, stamp, _now(), Step.Made);
            else _failed = wanted;
        }
        catch (Exception ex)
        {
            _failed = wanted;
            _log.Warn($"shell: the page for {wanted} could not be made ahead; it is made when it opens: {ex.Message}");
        }
    }
}

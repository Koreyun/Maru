using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Threading;
using Couch.Core.Idle;
using Couch.Core.Logging;
using Couch.Core.Power;
using Couch.Shell.Design.Controls;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>
/// The screensaver in the shell: Core's ArtModeState with a
/// clock and a screen. One timer, armed only for the next change the rules name (art mode due,
/// the dim, the TV off), so nothing runs between; every press goes through <see cref="Press"/>
/// first, and a press that wakes art mode is swallowed (the page never sees it). The view lies
/// over everything in the frame (pages, menus, hints, toasts), so waking leaves the page exactly
/// as it was: nothing under it moved. Every change is logged with why.
/// </summary>
public sealed class ArtModeHost
{
    private readonly Func<ArtModeWhere> _where;
    private readonly Func<IReadOnlyList<ArtSlide>> _slides;
    private readonly Func<string, Task<bool>> _tvOff;
    private readonly Func<ArtModeOptions> _options;
    private readonly ILogger _log;
    private readonly Func<DateTime> _now;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);

    /// <param name="where">Where the shell is now (couch mode, in front, a film, a game, the quick menu).</param>
    /// <param name="slides">The pictures, gathered when art mode comes up.</param>
    /// <param name="tvOff">Turns the TV off (the Power menu's port through the agent), with why; false when nothing was sent.</param>
    /// <param name="options">The settings, read again each time art mode could be due.</param>
    public ArtModeHost(ArtModeView view, Func<ArtModeWhere> where, Func<IReadOnlyList<ArtSlide>> slides, Func<string, Task<bool>> tvOff,
        Func<ArtModeOptions> options, ILogger log, Func<DateTime>? now = null)
    {
        View = view;
        _where = where;
        _slides = slides;
        _tvOff = tvOff;
        _options = options;
        _log = log;
        _now = now ?? (() => DateTime.UtcNow);
        var start = options();
        State = new ArtModeState(start, _now());
        _log.Line($"art mode: {start} (settings ScreensaverMinutes, ScreensaverDimMinutes, ScreensaverDimPercent, ScreensaverTvOffMinutes)");
        _timer.Tick += (_, _) => { _timer.Stop(); Check(); };
    }

    public ArtModeView View { get; }

    public ArtModeState State { get; }

    /// <summary>The timer is armed (tests: it never is while art mode is off, with the TV off, or held off with nothing to wait for).</summary>
    public bool Armed => _timer.IsEnabled;

    /// <summary>When the timer fires next (tests).</summary>
    public TimeSpan? ArmedFor => _timer.IsEnabled ? _timer.Interval : null;

    /// <summary>The TV-off requests made (tests).</summary>
    public int TvOffRequests { get; private set; }

    /// <summary>
    /// A press, before anything else sees it: true when it was swallowed (it woke art mode, or
    /// came just after as a held button's repeat). Otherwise the idle time starts again.
    /// </summary>
    public bool Press(string what)
    {
        bool showing = State.Showing;
        var outcome = State.Press(_now());
        if (showing)
        {
            View.Hide();
            _log.Line($"art mode: woken by {what}; the press was swallowed, the page is as it was");
            Arm(State.Tick(_now(), _where()).Next);
        }
        else if (!_timer.IsEnabled) { RefreshOptions(); Arm(State.Tick(_now(), _where()).Next); }
        return outcome == PressOutcome.Swallow;
    }

    /// <summary>Use that is not a press (the shell came back to the front, a stick nudged): the idle time starts again.</summary>
    public void Activity()
    {
        State.Activity(_now());
        if (!_timer.IsEnabled && !State.Showing) { RefreshOptions(); Arm(State.Tick(_now(), _where()).Next); }
    }

    /// <summary>Looks now: the time came, or something changed (couch mode, the front, the settings).</summary>
    public void Check()
    {
        if (!State.Showing) State.Update(_options());
        var step = State.Tick(_now(), _where());
        switch (step.Change)
        {
            case ArtChange.Started:
                var slides = _slides();
                View.Show(slides);
                _log.Line($"art mode: started ({step.Why}); {slides.Count} picture(s); it dims after {State.Options.DimAfter.TotalMinutes:0} min");
                break;
            case ArtChange.Dimmed:
                View.Dim(State.Options.DimBrightness);
                _log.Line($"art mode: dimmed to {State.Options.DimBrightness * 100:0} % ({step.Why}) to protect the panel");
                break;
            case ArtChange.TvOff:
                View.Pause();
                _ = TurnTvOff(step.Why);
                break;
            case ArtChange.Stopped:
                View.Hide();
                _log.Line($"art mode: ended without a press: {step.Why}");
                break;
        }
        Arm(step.Next);
    }

    private async Task TurnTvOff(string why)
    {
        TvOffRequests++;
        _log.Line($"art mode: before: dimmed, TV on; asking the agent to turn the TV off ({why}; setting ScreensaverTvOffMinutes)");
        bool sent;
        try { sent = await _tvOff($"the screensaver ({why})"); }
        catch (Exception ex) { _log.Warn("art mode: the TV-off request failed: " + ex.Message); sent = false; }
        _log.Line(sent ? "art mode: after: the agent was asked to turn the TV off; art mode stays, still, until a press"
            : "art mode: after: nothing was sent (no agent); the TV stays on, dimmed, and the pictures go on");
        // Held still for a TV that is off: one picture on a TV left on would burn in.
        if (!sent && State.Phase == ArtPhase.TvOff) View.Resume();
    }

    /// <summary>
    /// With no timer armed (art mode off in settings, or held off), the settings are read again before
    /// the timer is armed, at most every few seconds: otherwise turning "Screensaver after" from 0 to
    /// 10 on the Settings page did nothing until couch mode started again.
    /// </summary>
    private void RefreshOptions()
    {
        var now = _now();
        if (now - _optionsReadUtc < OptionsReadEvery && now >= _optionsReadUtc) return;
        _optionsReadUtc = now;
        var before = State.Options;
        State.Update(_options());
        if (State.Options != before) _log.Line($"art mode: settings changed: {State.Options}");
    }

    private static readonly TimeSpan OptionsReadEvery = TimeSpan.FromSeconds(5);
    private DateTime _optionsReadUtc = DateTime.MinValue;

    private void Arm(TimeSpan? next)
    {
        _timer.Stop();
        if (next is not { } wait) return;
        _timer.Interval = wait > TimeSpan.FromMilliseconds(50) ? wait : TimeSpan.FromMilliseconds(50);
        _timer.Start();
    }

    /// <summary>Stops everything (the shell is closing).</summary>
    public void Stop()
    {
        _timer.Stop();
        View.Hide();
    }

    /// <summary>The Power menu's TV off as the screensaver's port.</summary>
    public static Func<string, Task<bool>> TvOffThrough(ShellPower power) => why => power.Request(PowerAction.TvOff, why);
}

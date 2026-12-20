using System;
using System.Collections.Generic;
using Couch.Core.Input;

namespace Couch.Shell.Input;

/// <summary>
/// Turns controller readings into NavActions, the same on every screen:
/// <list type="bullet">
/// <item>A, B, X, Y, LB, RB fire once when they go down (edge detection). LB and RB repeat like
/// directions while <see cref="ShouldersRepeat"/> (the player: the TV's volume).</item>
/// <item>Directions (D-pad and left stick), the triggers (page up and down) and the right stick
/// (scroll) fire when pushed, then repeat while held after <see cref="InitialRepeatDelay"/>,
/// at <see cref="RepeatInterval"/>, speeding up to <see cref="FastRepeatInterval"/> on a long hold.</item>
/// <item>Start (Menu) and View fire when let go, and only when the other one was not pressed
/// during the hold: View + Start held together is the quick menu chord, which the agent watches.</item>
/// </list>
/// The left stick uses its stronger axis with hysteresis (press at <see cref="StickPressThreshold"/>,
/// let go below <see cref="StickReleaseThreshold"/>), so it neither flickers nor drifts; XInput's
/// Y axis is positive UP. Pure: the caller polls and passes the time.
/// </summary>
public sealed class GamepadNavigator
{
    /// <summary>How long a direction is held before it starts repeating.</summary>
    public static readonly TimeSpan InitialRepeatDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>Time between repeats once repeating.</summary>
    public static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(110);

    /// <summary>The quickest repeat, reached on a long hold.</summary>
    public static readonly TimeSpan FastRepeatInterval = TimeSpan.FromMilliseconds(55);

    /// <summary>After this long held, the repeat starts to speed up...</summary>
    public static readonly TimeSpan AccelerateAfter = TimeSpan.FromMilliseconds(1200);

    /// <summary>...reaching <see cref="FastRepeatInterval"/> this much later.</summary>
    public static readonly TimeSpan AccelerateOver = TimeSpan.FromMilliseconds(1000);

    /// <summary>Stick deflection (of 32767) that counts as pushing in a direction (about half way).</summary>
    public const int StickPressThreshold = 16000;

    /// <summary>Below this the stick direction counts as let go (hysteresis).</summary>
    public const int StickReleaseThreshold = 12000;

    /// <summary>A trigger (0..255) pulled this far is a press; let go below <see cref="TriggerReleaseThreshold"/>.</summary>
    public const int TriggerPressThreshold = 128;

    public const int TriggerReleaseThreshold = 64;

    /// <summary>Start or View held longer than this is not a tap (it was the start of a chord, or a rest).</summary>
    public static readonly TimeSpan TapMax = TimeSpan.FromMilliseconds(900);

    private static readonly (GamepadButtons Button, NavAction Action)[] ButtonMap =
    [
        (GamepadButtons.DPadUp, NavAction.Up),
        (GamepadButtons.DPadDown, NavAction.Down),
        (GamepadButtons.DPadLeft, NavAction.Left),
        (GamepadButtons.DPadRight, NavAction.Right),
        (GamepadButtons.A, NavAction.Activate),
        (GamepadButtons.B, NavAction.Back),
        (GamepadButtons.Guide, NavAction.Guide),
        (GamepadButtons.X, NavAction.X),
        (GamepadButtons.Y, NavAction.Y),
        (GamepadButtons.LeftShoulder, NavAction.PreviousTab),
        (GamepadButtons.RightShoulder, NavAction.NextTab),
    ];

    /// <summary>
    /// LB and RB repeat while held, as directions do (the page in front says so: the player,
    /// where they are the TV's volume). Elsewhere they fire once, so a held RB never runs
    /// through the top tabs.
    /// </summary>
    public bool ShouldersRepeat { get; set; }

    private bool RepeatsNow(NavAction a) => a.Repeats() || (ShouldersRepeat && a is NavAction.PreviousTab or NavAction.NextTab);

    private readonly HashSet<NavAction> _held = [];
    private NavAction? _stick, _rightStick;
    private bool _leftTrigger, _rightTrigger;
    private NavAction? _repeating;
    private readonly List<NavAction> _pressed = []; // the repeating actions held, the newest last (not those held when the pad was picked up)
    private TimeSpan _pressedAt, _nextRepeat;
    private bool _primed;
    private bool _lost; // the last reading had no controller
    private readonly Tap _start = new(GamepadButtons.Start, GamepadButtons.Back, NavAction.Menu);
    private readonly Tap _view = new(GamepadButtons.Back, GamepadButtons.Start, NavAction.View);

    /// <summary>
    /// Forget what is held. The next reading is taken as the starting point without producing
    /// actions, so a button already down (the A that launched a game, say) does not fire when
    /// the shell gets the controller back.
    /// </summary>
    public void Reset()
    {
        _resets++;
        _held.Clear();
        _stick = _rightStick = null;
        _leftTrigger = _rightTrigger = false;
        _repeating = null;
        _pressed.Clear();
        _start.Reset();
        _view.Reset();
        _primed = false;
    }

    private int _resets;

    /// <summary>
    /// Reads once and hands each action to <paramref name="act"/>, stopping as soon as one of them
    /// made the caller <see cref="Reset"/> (the press woke the screensaver or the TV, or brought
    /// the quick menu up): the rest of that reading is not acted on either. Before, a diagonal on
    /// the D-pad (Up and Right in one reading) woke the screensaver with Up and moved focus with
    /// Right, where a press that wakes it is never acted on.
    /// </summary>
    public void Run(GamepadState state, TimeSpan now, Action<NavAction> act)
    {
        int resets = _resets;
        foreach (var action in Update(state, now))
        {
            act(action);
            if (_resets != resets) return;
        }
    }

    /// <summary>The time between repeats after the direction has been held this long (it speeds up on a long hold).</summary>
    public static TimeSpan RepeatIntervalAfter(TimeSpan held)
    {
        if (held <= AccelerateAfter) return RepeatInterval;
        double t = Math.Min(1, (held - AccelerateAfter) / AccelerateOver);
        return RepeatInterval - (RepeatInterval - FastRepeatInterval) * t;
    }

    /// <summary>The actions this reading produces, in a fixed order.</summary>
    public IReadOnlyList<NavAction> Update(GamepadState state, TimeSpan now)
    {
        // Back after a dropout (Bluetooth range, a weak battery): what is still held was pressed
        // before it, and pressing it again would launch a game or confirm a dialog a second time.
        if (!state.Connected) _lost = true;
        else if (_lost) { _lost = false; _primed = false; }
        var held = Held(state);
        var actions = new List<NavAction>();
        if (!_primed)
        {
            _primed = true;
            _held.UnionWith(held);
            _start.Prime(state);
            _view.Prime(state);
            return actions;
        }

        foreach (var a in held)
        {
            if (_held.Contains(a)) continue;
            actions.Add(a);
            if (RepeatsNow(a))
            {
                // The newest repeating action is the one that repeats.
                Repeat(a, now);
                _pressed.Remove(a);
                _pressed.Add(a);
            }
        }
        _held.Clear();
        _held.UnionWith(held);

        _pressed.RemoveAll(a => !held.Contains(a));
        if (_repeating is { } r)
        {
            if (!held.Contains(r))
            {
                // Down held and Right brushed: Down goes on once Right is let go, after the first delay again.
                _repeating = null;
                if (_pressed.Count > 0 && RepeatsNow(_pressed[^1])) Repeat(_pressed[^1], now);
            }
            else if (!actions.Contains(r) && now >= _nextRepeat)
            {
                actions.Add(r);
                var interval = RepeatIntervalAfter(now - _pressedAt);
                // After a stall (a slow frame) do not fire a burst to catch up.
                _nextRepeat = now - _nextRepeat > interval ? now + interval : _nextRepeat + interval;
            }
        }

        if (state.Connected)
        {
            if (_start.Update(state, now) is { } menu) actions.Add(menu);
            if (_view.Update(state, now) is { } view) actions.Add(view);
        }
        else
        {
            _start.Reset();
            _view.Reset();
        }
        return actions;
    }

    private void Repeat(NavAction a, TimeSpan now)
    {
        _repeating = a;
        _pressedAt = now;
        _nextRepeat = now + InitialRepeatDelay;
    }

    private List<NavAction> Held(GamepadState state)
    {
        var held = new List<NavAction>();
        if (!state.Connected)
        {
            _stick = _rightStick = null;
            _leftTrigger = _rightTrigger = false;
            return held;
        }
        foreach (var (button, action) in ButtonMap)
            if (state.Has(button)) held.Add(action);
        _stick = StickDirection(state.LeftX, state.LeftY, _stick);
        if (_stick is { } s && !held.Contains(s)) held.Add(s);
        _rightStick = ScrollDirection(state.RightY, _rightStick);
        if (_rightStick is { } rs) held.Add(rs);
        _leftTrigger = Trigger(state.LeftTrigger, _leftTrigger);
        _rightTrigger = Trigger(state.RightTrigger, _rightTrigger);
        if (_leftTrigger) held.Add(NavAction.PageUp);
        if (_rightTrigger) held.Add(NavAction.PageDown);
        return held;
    }

    /// <summary>A trigger with hysteresis: pressed past the press threshold, released below the release one.</summary>
    public static bool Trigger(byte value, bool wasPressed) =>
        wasPressed ? value >= TriggerReleaseThreshold : value >= TriggerPressThreshold;

    /// <summary>The right stick's vertical scroll (up is positive in XInput), with the same hysteresis as the left stick.</summary>
    public static NavAction? ScrollDirection(short y, NavAction? previous)
    {
        int ay = Math.Abs((int)y);
        if (previous is { } p && ay >= StickReleaseThreshold && (p == NavAction.ScrollUp ? y > 0 : y < 0)) return p;
        if (ay < StickPressThreshold) return null;
        return y > 0 ? NavAction.ScrollUp : NavAction.ScrollDown;
    }

    /// <summary>The stick's direction (stronger axis), keeping the previous one until it drops below the release threshold.</summary>
    public static NavAction? StickDirection(short x, short y, NavAction? previous)
    {
        int ax = Math.Abs((int)x), ay = Math.Abs((int)y);
        if (previous is { } p)
        {
            bool horizontal = p is NavAction.Left or NavAction.Right;
            int along = horizontal ? ax : ay;
            bool sameSign = p switch
            {
                NavAction.Left => x < 0,
                NavAction.Right => x > 0,
                NavAction.Up => y > 0,
                _ => y < 0,
            };
            int across = horizontal ? ay : ax;
            bool otherAxisTakesOver = across >= StickPressThreshold && across > along;
            if (sameSign && along >= StickReleaseThreshold && !otherAxisTakesOver) return p;
        }
        if (Math.Max(ax, ay) < StickPressThreshold) return null;
        if (ax > ay) return x > 0 ? NavAction.Right : NavAction.Left;
        // XInput: thumb Y is positive when pushed UP.
        return y > 0 ? NavAction.Up : NavAction.Down;
    }

    /// <summary>Start or View: fires on release, if it was a tap and its chord partner never joined in.</summary>
    private sealed class Tap(GamepadButtons button, GamepadButtons partner, NavAction action)
    {
        private bool _down, _spoiled;
        private TimeSpan _since;

        public void Reset() { _down = false; _spoiled = false; }

        /// <summary>A button already down when the pad is picked up never fires.</summary>
        public void Prime(GamepadState s) { _down = s.Has(button); _spoiled = _down; }

        public NavAction? Update(GamepadState s, TimeSpan now)
        {
            bool down = s.Has(button);
            if (down && !_down) { _down = true; _spoiled = s.Has(partner); _since = now; return null; }
            if (down) { if (s.Has(partner)) _spoiled = true; return null; }
            if (!_down) return null;
            _down = false;
            bool fire = !_spoiled && now - _since <= TapMax;
            _spoiled = false;
            return fire ? action : null;
        }
    }
}

using Couch.Core.Input;

namespace Couch.Core.QuickMenu;

/// <summary>
/// Buttons of the controller held together: they open the quick menu, start couch mode or go back
/// to the desk (settings QuickMenuButtons, CouchButtons, DeskButtons; View and Menu unless
/// changed). The Xbox button (Guide) by itself counts as it is pressed, since holding it switches
/// the controller off; it is read by XInputGamepad (setting ReadXboxButton).
///
/// Pure: the caller polls the pad and passes the time. One hold fires once; the buttons must be
/// let go before the chord can fire again, and a chord already held when watching starts (or
/// after <see cref="Reset"/>) does not fire until it is released and pressed again.
/// </summary>
public sealed class QuickMenuChord
{
    /// <summary>The chord: View (Back) and Start, the two small buttons in the middle of an Xbox pad.</summary>
    public const GamepadButtons Buttons = GamepadButtons.Back | GamepadButtons.Start;

    /// <summary>How long the chord must be held. Long enough that a game's own View+Start tap does not open it.</summary>
    public static readonly TimeSpan DefaultHold = TimeSpan.FromMilliseconds(500);

    /// <summary>How often the agent reads the pad while watching for the chord (about 30 times a second).</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(33);

    private readonly Func<GamepadButtons> _buttons;
    private GamepadButtons _last;
    private TimeSpan? _heldSince;
    private bool _fired;
    private bool _guideDown;
    private bool _connected;
    private bool _primed;

    /// <param name="buttons">The buttons now, asked at each reading so a changed setting counts at once; none: never fires. Null: View and Menu.</param>
    public QuickMenuChord(TimeSpan? hold = null, Func<GamepadButtons>? buttons = null)
    {
        Hold = hold is { } h && h > TimeSpan.Zero ? h : DefaultHold;
        _buttons = buttons ?? (() => Buttons);
    }

    public TimeSpan Hold { get; }

    /// <summary>What made the last <see cref="Update"/> fire, for the log.</summary>
    public string LastTrigger { get; private set; } = "";

    /// <summary>Forget what is held; a chord held right now must be released before it can fire.</summary>
    public void Reset()
    {
        _primed = false;
        _heldSince = null;
        _fired = false;
        _guideDown = false;
    }

    /// <summary>
    /// The controller was just switched on: buttons held since then count without letting go, but a
    /// Guide seen down is that press.
    /// </summary>
    public void JustSwitchedOn(TimeSpan now)
    {
        Reset();
        Update(new GamepadState(true, _buttons() == GamepadButtons.Guide ? GamepadButtons.Guide : GamepadButtons.None, 0, 0), now);
    }

    /// <summary>True exactly once per hold of the buttons (or press of Guide, when it is chosen alone).</summary>
    public bool Update(GamepadState state, TimeSpan now)
    {
        var buttons = _buttons();
        if (buttons != _last) { Reset(); _last = buttons; }
        if (buttons == GamepadButtons.None) return false;
        bool alone = buttons == GamepadButtons.Guide;
        bool chord = !alone && state.Connected && state.Has(buttons);
        bool guide = alone && state.Connected && state.Has(GamepadButtons.Guide);

        if (!_primed)
        {
            _primed = true;
            // Already held when we started looking: wait for a fresh press.
            _fired = chord;
            _heldSince = chord ? now : null;
            _guideDown = guide;
            _connected = state.Connected;
            return false;
        }

        bool fire = false;
        // Guide is also the pad's on switch: held as the pad connects, it is that press, not one for the menu.
        if (state.Connected && !_connected) _guideDown = guide;
        _connected = state.Connected;
        if (guide && !_guideDown) { fire = true; LastTrigger = "the Xbox button pressed"; }
        _guideDown = guide;

        if (!chord)
        {
            _heldSince = null;
            _fired = false;
            return fire;
        }
        _heldSince ??= now;
        if (!_fired && now - _heldSince.Value >= Hold)
        {
            _fired = true;
            if (!fire) { fire = true; LastTrigger = $"{PadCombo.Show(buttons)} held {Hold.TotalMilliseconds:0} ms"; }
        }
        return fire;
    }
}

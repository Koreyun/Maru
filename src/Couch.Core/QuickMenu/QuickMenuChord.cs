using Couch.Core.Input;

namespace Couch.Core.QuickMenu;

/// <summary>
/// Opens the quick menu from the controller. The natural button is Guide (the Xbox button), but
/// the public XInputGetState never reports it (known gap), so the quick menu also opens by a
/// chord: hold View (Back) and Start together for <see cref="DefaultHold"/>. The chord is a
/// workaround, so it is a setting that can be switched off (CouchSettings.QuickMenuChord).
///
/// Guide stays wired as a hook: a reading with the Guide bit set opens the menu at once. Today
/// nothing sets that bit. Later sources that could: Windows.Gaming.Input (RawGameController
/// button states; the typed Gamepad API has no Guide flag) or the undocumented
/// XInputGetStateEx (xinput1_4 ordinal 100). Neither is used yet; both need testing on the PC.
///
/// Pure: the caller polls the pad and passes the time. One hold fires once; both buttons must be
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

    private readonly bool _chordEnabled;
    private TimeSpan? _heldSince;
    private bool _fired;
    private bool _guideDown;
    private bool _connected;
    private bool _primed;

    public QuickMenuChord(TimeSpan? hold = null, bool chordEnabled = true)
    {
        Hold = hold is { } h && h > TimeSpan.Zero ? h : DefaultHold;
        _chordEnabled = chordEnabled;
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

    /// <summary>True exactly once per hold of the chord (or press of Guide).</summary>
    public bool Update(GamepadState state, TimeSpan now)
    {
        bool chord = state.Connected && state.Has(Buttons);
        bool guide = state.Connected && state.Has(GamepadButtons.Guide);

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
        if (guide && !_guideDown) { fire = true; LastTrigger = "Guide"; }
        _guideDown = guide;

        if (!chord)
        {
            _heldSince = null;
            _fired = false;
            return fire;
        }
        _heldSince ??= now;
        if (_chordEnabled && !_fired && now - _heldSince.Value >= Hold)
        {
            _fired = true;
            if (!fire) { fire = true; LastTrigger = $"View + Start held {Hold.TotalMilliseconds:0} ms"; }
        }
        return fire;
    }
}

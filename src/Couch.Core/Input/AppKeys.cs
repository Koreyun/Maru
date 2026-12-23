using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Input;

// The controller in web apps that listen to the keyboard only. YouTube's TV screens (youtube.com/tv)
// read no controller but answer the arrows,
// Enter and Escape (back), so while such an app has the front the agent turns the pad into those
// keys. The rules are here, without Windows; the agent reads the pad and Platform.Windows sends the
// keys (SendInput). Nothing is sent while the app is not in front, while mouse mode is on, or at
// the desk, so a game's own reading of the pad is never touched.

/// <summary>The keys a keyboard-only TV site understands.</summary>
public enum AppKey { Up, Down, Left, Right, Enter, Escape, Space }

/// <summary>The keyboard as AppKeys drives it. Platform.Windows sends it with SendInput; tests record it.</summary>
public interface IKeyOutput
{
    /// <summary>Presses and lets go of one key.</summary>
    void Tap(AppKey key);
}

/// <summary>
/// Turns pad readings into key taps: the D-pad or the left stick (pushed past half way, the larger
/// axis wins) is the arrows, A is Enter, B is Escape, X is Space (play and pause in YouTube's
/// player, a space in its search). A held direction repeats like Maru's own
/// lists: first after <see cref="RepeatDelay"/>, then every <see cref="RepeatEvery"/>, faster
/// (<see cref="RepeatFast"/>) after <see cref="FastAfter"/>. A button or direction already held
/// when the keys start (the A that opened the app) must be let go first. View held stops A, B and X
/// (its chords are Maru's own).
/// </summary>
public sealed class AppKeysMapper
{
    public static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan RepeatEvery = TimeSpan.FromMilliseconds(130);
    public static readonly TimeSpan RepeatFast = TimeSpan.FromMilliseconds(70);
    public static readonly TimeSpan FastAfter = TimeSpan.FromMilliseconds(1500);

    /// <summary>The stick counts as pushed past this share of its travel, and as back at rest under <see cref="StickRelease"/>.</summary>
    public const double StickPress = 0.5;
    public const double StickRelease = 0.35;

    private AppKey? _direction;
    private TimeSpan _heldSince, _nextRepeat;
    private bool _a, _b, _x;
    private bool _ready;

    /// <summary>One reading at <paramref name="now"/> (any steady clock).</summary>
    public void Step(GamepadState pad, TimeSpan now, IKeyOutput keys)
    {
        if (!pad.Connected)
        {
            Release();
            return;
        }
        var direction = Direction(pad, _direction);
        bool a = pad.Has(GamepadButtons.A), b = pad.Has(GamepadButtons.B), x = pad.Has(GamepadButtons.X);
        bool view = pad.Has(GamepadButtons.Back);
        if (!_ready)
        {
            // Started (or started again) with something held: it is not a press until let go.
            if (direction is null && !a && !b && !x) _ready = true;
            _direction = direction;
            _a = a;
            _b = b;
            _x = x;
            return;
        }

        if (direction != _direction)
        {
            _direction = direction;
            if (direction is { } d)
            {
                keys.Tap(d);
                _heldSince = now;
                _nextRepeat = now + RepeatDelay;
            }
        }
        else if (direction is { } d && now >= _nextRepeat)
        {
            keys.Tap(d);
            _nextRepeat = now + (now - _heldSince >= FastAfter ? RepeatFast : RepeatEvery);
        }

        if (a && !_a && !view) keys.Tap(AppKey.Enter);
        if (b && !_b && !view) keys.Tap(AppKey.Escape);
        if (x && !_x && !view) keys.Tap(AppKey.Space);
        _a = a;
        _b = b;
        _x = x;
    }

    /// <summary>Forgets what was held: the next start waits for the pad to be let go.</summary>
    public void Release()
    {
        _ready = false;
        _direction = null;
        _a = _b = _x = false;
    }

    private static AppKey? Direction(GamepadState pad, AppKey? was)
    {
        if (pad.Has(GamepadButtons.DPadUp)) return AppKey.Up;
        if (pad.Has(GamepadButtons.DPadDown)) return AppKey.Down;
        if (pad.Has(GamepadButtons.DPadLeft)) return AppKey.Left;
        if (pad.Has(GamepadButtons.DPadRight)) return AppKey.Right;
        double x = pad.LeftX / 32767.0, y = pad.LeftY / 32767.0; // XInput's Y is positive up
        double length = Math.Sqrt(x * x + y * y);
        if (length < (was is null ? StickPress : StickRelease)) return null;
        return Math.Abs(x) > Math.Abs(y) ? (x > 0 ? AppKey.Right : AppKey.Left) : (y > 0 ? AppKey.Up : AppKey.Down);
    }
}

/// <summary>What the agent knows when it decides whether the pad is keys now.</summary>
public sealed record AppKeysConditions(bool Enabled, bool InCouch, bool ShellConnected, string? App, bool AppInFront, bool MouseModeOn)
{
    /// <summary>Why the keys are off now, or null when they are on.</summary>
    public string? WhyOff() =>
        !Enabled ? "WebAppControllerKeys is off"
        : !InCouch ? "not in couch mode"
        : !ShellConnected ? "no shell"
        : App is null ? "no keyboard-only app is running"
        : MouseModeOn ? "mouse mode is on"
        : !AppInFront ? "the app is not in front"
        : null;
}

/// <summary>
/// The agent's turn for the controller as keys, like MouseModePoller: reads the pad about 60 times
/// a second while a keyboard-only app has the front and nothing else is in the way, otherwise
/// reads nothing and waits <see cref="IdleInterval"/>. Each change is logged with what it was and
/// why. Pure: the caller sleeps for what <see cref="Step"/> returns.
/// </summary>
public sealed class AppKeysPoller(IGamepad pad, AppKeysMapper mapper, IKeyOutput keys, ILogger log, Func<AppKeysConditions> conditions)
{
    public static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(16);

    private bool _on;
    private string? _app;
    private Heard? _heard;

    /// <summary>Passes the taps on and says the first one after a start in the log: the log then shows whether keys were sent at all.</summary>
    private sealed class Heard(IKeyOutput keys, ILogger log, string? app) : IKeyOutput
    {
        private bool _said;

        public void Tap(AppKey key)
        {
            keys.Tap(key);
            if (_said) return;
            _said = true;
            log.Line($"app keys: first key sent to {app} since they came on: {key}");
        }
    }

    public bool On => _on;

    public TimeSpan Step(TimeSpan now)
    {
        var c = conditions();
        string? off = c.WhyOff();
        if (off is not null)
        {
            if (_on) log.Line($"app keys: on -> off for {_app} ({off}); the controller is no longer turned into keys");
            _on = false;
            mapper.Release();
            return IdleInterval;
        }
        if (!_on)
        {
            log.Line($"app keys: off -> on for {c.App}: stick and D-pad are the arrows, A is Enter, B is Escape, X is Space");
            _on = true;
            _app = c.App;
            _heard = new Heard(keys, log, c.App);
            mapper.Release(); // whatever is held now (the A that opened it) waits to be let go
        }
        mapper.Step(pad.Read(), now, _heard ?? keys);
        return ActiveInterval;
    }
}

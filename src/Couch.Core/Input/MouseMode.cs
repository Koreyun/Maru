using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Input;

// Mouse mode on the controller, for launchers and web apps that
// need a mouse. Off by default; while it is off nothing is ever sent, so a game's own reading of
// the pad (XInput is shared, never exclusive) is untouched. The rules are here, without Windows;
// the agent reads the pad and Platform.Windows sends the mouse input (SendInput).

public enum MouseButton { Left, Right }

/// <summary>The mouse as mouse mode drives it. Platform.Windows sends it with SendInput; tests record
/// it.</summary>
public interface IMouseOutput
{
    /// <summary>Moves the pointer by this many pixels (positive: right and down).</summary>
    void Move(int dx, int dy);

    void Button(MouseButton button, bool down);

    /// <summary>Turns the wheel: <paramref name="delta"/> in Windows' units (120 a notch, positive:
    /// up or right).</summary>
    void Wheel(int delta, bool horizontal);
}

/// <summary>What mouse mode shows on screen: a short note as it turns on or off, and a small mark
/// while it is on.</summary>
public interface IMouseModeIndicator
{
    void Show(bool on, string text);
}

public sealed record MouseModeOptions
{
    /// <summary>The stick that moves the pointer; the other one scrolls (Edge on the Xbox: left
    /// points, right scrolls).</summary>
    public bool PointerOnLeftStick { get; init; } = true;

    /// <summary>The pointer's speed with the stick all the way over, in pixels a second.</summary>
    public double SpeedPixelsPerSecond { get; init; } = 1400;

    /// <summary>0 to 1: the curve's bend (exponent 1 + 2 x this). 0 follows the stick evenly.</summary>
    public double Acceleration { get; init; } = 0.5;

    /// <summary>A stick inside this share of its travel counts as at rest (XInput's own suggestion
    /// for the left stick is 24 %).</summary>
    public double DeadZone { get; init; } = 0.24;

    /// <summary>Wheel notches a second with the scroll stick all the way over.</summary>
    public double ScrollNotchesPerSecond { get; init; } = 14;

    /// <summary>Holding View and clicking a stick turns it on and off.</summary>
    public bool Shortcut { get; init; } = true;

    public static MouseModeOptions From(Settings.CouchSettings s) => new()
    {
        PointerOnLeftStick = !string.Equals(s.MouseModeStick, "right", StringComparison.OrdinalIgnoreCase),
        SpeedPixelsPerSecond = Math.Clamp(s.MouseModeSpeed, 200, 4000),
        Acceleration = Math.Clamp(s.MouseModeAcceleration, 0, 100) / 100.0,
        DeadZone = Math.Clamp(s.MouseModeDeadZone, 5, 50) / 100.0,
        Shortcut = s.MouseModeShortcut,
    };

    public override string ToString() =>
        $"pointer on the {(PointerOnLeftStick ? "left" : "right")} stick, {SpeedPixelsPerSecond:0} px/s, acceleration {Acceleration:0.##}, dead zone {DeadZone:0.##}, shortcut {(Shortcut ? "on" : "off")}";
}

/// <summary>The stick to pointer and wheel arithmetic.</summary>
public static class StickMath
{
    /// <summary>
    /// A stick's position (XInput's -32768..32767, Y up) shaped for the pointer: a round dead
    /// zone (a stick at rest never drifts), the rest rescaled to 0..1 so movement starts gently at
    /// its edge, then bent by the curve (exponent 1 + 2 x acceleration). Y comes back screen-wise
    /// (positive down). Length at most 1.
    /// </summary>
    public static (double X, double Y) Shape(short x, short y, double deadZone, double acceleration)
    {
        double fx = x / 32767.0, fy = -y / 32767.0;
        double length = Math.Sqrt(fx * fx + fy * fy);
        if (length <= deadZone || length == 0) return (0, 0);
        double scaled = Math.Min(1, (length - deadZone) / (1 - deadZone));
        double curved = Math.Pow(scaled, 1 + 2 * Math.Clamp(acceleration, 0, 1));
        return (fx / length * curved, fy / length * curved);
    }
}

/// <summary>
/// Turns pad readings into mouse input while mouse mode is on: the pointer stick moves the
/// pointer, the other stick turns the wheel (up and down, and sideways), A is the left button,
/// B the right one. Fractions of a pixel or a wheel step are carried to the next reading so slow
/// movement is smooth. Held buttons are let go when the mode stops (<see cref="Release"/>), so
/// nothing is left pressed. View held (the shortcut) stops the clicks, so its stick click never
/// clicks.
/// </summary>
public sealed class MouseMapper(MouseModeOptions options)
{
    private double _carryX, _carryY, _carryWheel, _carryHWheel;
    private bool _left, _right;
    // A button still down from before (the A that chose "Mouse mode" in the quick menu, or any
    // press while the quick menu or the shell had the front) is not a click: after Release it
    // must be let go once before it presses the mouse button.
    private bool _leftReady = true, _rightReady = true;

    public MouseModeOptions Options { get; set; } = options;

    /// <summary>One reading, <paramref name="seconds"/> after the last one (capped at 0.1 s so a
    /// stall never flings the pointer).</summary>
    public void Step(GamepadState pad, double seconds, IMouseOutput mouse)
    {
        if (!pad.Connected)
        {
            Release(mouse);
            return;
        }
        double dt = Math.Clamp(seconds, 0, 0.1);
        var o = Options;
        var (px, py) = o.PointerOnLeftStick ? StickMath.Shape(pad.LeftX, pad.LeftY, o.DeadZone, o.Acceleration) : StickMath.Shape(pad.RightX, pad.RightY, o.DeadZone, o.Acceleration);
        var (sx, sy) = o.PointerOnLeftStick ? StickMath.Shape(pad.RightX, pad.RightY, o.DeadZone, 0) : StickMath.Shape(pad.LeftX, pad.LeftY, o.DeadZone, 0);

        _carryX += px * o.SpeedPixelsPerSecond * dt;
        _carryY += py * o.SpeedPixelsPerSecond * dt;
        int dx = (int)Math.Truncate(_carryX), dy = (int)Math.Truncate(_carryY);
        _carryX -= dx;
        _carryY -= dy;
        if (dx != 0 || dy != 0) mouse.Move(dx, dy);

        // Stick up scrolls up (the wheel's positive); stick right scrolls right.
        _carryWheel += -sy * o.ScrollNotchesPerSecond * 120 * dt;
        _carryHWheel += sx * o.ScrollNotchesPerSecond * 120 * dt;
        int wheel = (int)Math.Truncate(_carryWheel), hwheel = (int)Math.Truncate(_carryHWheel);
        _carryWheel -= wheel;
        _carryHWheel -= hwheel;
        if (wheel != 0) mouse.Wheel(wheel, horizontal: false);
        if (hwheel != 0) mouse.Wheel(hwheel, horizontal: true);
        if (sy == 0) _carryWheel = 0;
        if (sx == 0) _carryHWheel = 0;

        bool viewHeld = pad.Has(GamepadButtons.Back);
        bool a = pad.Has(GamepadButtons.A), b = pad.Has(GamepadButtons.B);
        if (!a) _leftReady = true;
        if (!b) _rightReady = true;
        Set(ref _left, a && _leftReady && !viewHeld, MouseButton.Left, mouse);
        Set(ref _right, b && _rightReady && !viewHeld, MouseButton.Right, mouse);
    }

    /// <summary>Lets go of any button mouse mode holds and forgets the carried fractions.</summary>
    public void Release(IMouseOutput mouse)
    {
        Set(ref _left, false, MouseButton.Left, mouse);
        Set(ref _right, false, MouseButton.Right, mouse);
        _leftReady = _rightReady = false;
        _carryX = _carryY = _carryWheel = _carryHWheel = 0;
    }

    public bool Holding => _left || _right;

    private static void Set(ref bool held, bool now, MouseButton button, IMouseOutput mouse)
    {
        if (held == now) return;
        held = now;
        mouse.Button(button, now);
    }
}

/// <summary>
/// The shortcut: View held and a stick clicked (either stick) toggles mouse mode, once per click.
/// A click already down when watching starts, or after <see cref="Reset"/>, must be let go first.
/// </summary>
public sealed class MouseModeShortcut
{
    private bool _clickDown;
    private bool _primed;

    public void Reset() => _primed = false;

    public bool Update(GamepadState pad)
    {
        bool click = pad.Connected && (pad.Has(GamepadButtons.LeftThumb) || pad.Has(GamepadButtons.RightThumb));
        bool view = pad.Connected && pad.Has(GamepadButtons.Back);
        if (!_primed)
        {
            _primed = true;
            _clickDown = click;
            return false;
        }
        bool fire = view && click && !_clickDown;
        _clickDown = click;
        return fire;
    }
}

/// <summary>Who has the front, as mouse mode cares: Maru's shell, its quick menu, or anything else (a
/// game, an app, a launcher).</summary>
public enum FrontOwner { Other, Shell, QuickMenu }

/// <summary>
/// Whether mouse mode is on, and the rules that turn it off by itself: Maru's own shell coming
/// to the front (it is driven by the pad as a TV interface, never by the pointer), couch mode
/// ending, the controller going. While the shell or its quick menu has the front nothing is sent
/// even if it is on (<see cref="Active"/>); the quick menu does not turn it off, so it can be
/// switched from there. Every change is logged with what it was and what it is now, and shown.
/// </summary>
public sealed class MouseModeState(ILogger log, IMouseModeIndicator? indicator = null)
{
    public const string OnText = "Mouse mode on";
    public const string OffText = "Mouse mode off";
    public const string OnHint = "Hold View and click a stick to turn it off";
    /// <summary>The small mark that stays while it is on.</summary>
    public const string MarkText = "Mouse mode";

    private FrontOwner _front = FrontOwner.Other;

    /// <summary>A line in the log, beside mouse mode's own.</summary>
    public void Note(string line) => log.Line(line);

    public bool On { get; private set; }

    /// <summary>Raised after it turned on (true) or off (false).</summary>
    public event Action<bool>? Changed;

    /// <summary>Mouse input is sent now: on, and not while Maru's shell or quick menu has the
    /// front.</summary>
    public bool Active => On && _front == FrontOwner.Other;

    public void Set(bool on, string why)
    {
        if (On == on) return;
        bool before = On;
        On = on;
        log.Line($"mouse mode: {(before ? "on" : "off")} -> {(on ? "on" : "off")} ({why}); front: {_front}");
        indicator?.Show(on, on ? OnText : OffText);
        Changed?.Invoke(on);
    }

    public void Toggle(string why) => Set(!On, why);

    /// <summary>Who has the front now. Maru's shell coming to the front turns it off.</summary>
    public void Front(FrontOwner owner)
    {
        if (owner == _front) return;
        var was = _front;
        _front = owner;
        if (owner == FrontOwner.Shell && On) Set(false, $"{Brand.AppName}'s shell came to the front (was {was})");
    }
}

/// <summary>
/// The agent's turn for mouse mode, like QuickMenuPoller: in couch mode with a shell connected it
/// reads the pad (every <see cref="WatchInterval"/> for the shortcut, every <see cref="ActiveInterval"/>
/// while on); at the desk it reads nothing and turns mouse mode off. Pure: the caller sleeps for what
/// <see cref="Step"/> returns.
/// </summary>
public sealed class MouseModePoller(IGamepad pad, MouseModeState state, MouseMapper mapper, MouseModeShortcut shortcut, IMouseOutput mouse,
    Func<bool> shellConnected, Func<bool> inCouch, Func<FrontOwner> front, Func<bool>? gameRunning = null)
{
    private bool _shortcutHeldLogged;

    public static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(33);
    public static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(8);

    private TimeSpan? _last;
    private bool _watching;

    public long PadReads { get; private set; }

    public TimeSpan Step(TimeSpan now)
    {
        if (!shellConnected() || !inCouch())
        {
            if (state.On) Off("couch mode ended or the shell went");
            _watching = false;
            _last = null;
            return IdleInterval;
        }
        if (!_watching) shortcut.Reset();
        _watching = true;
        state.Front(front());
        if (!state.On) mapper.Release(mouse);
        PadReads++;
        var reading = pad.Read();
        // Not inside a game started from Maru: View and a stick click are the game's own (a web app,
        // a launcher before the game, the desk and the quick menu's row still work).
        if (mapper.Options.Shortcut && shortcut.Update(reading))
        {
            if (!state.On && gameRunning?.Invoke() == true) // on, it turns off as its own hint says
            {
                if (!_shortcutHeldLogged) state.Note("mouse mode: the shortcut was pressed during a game; left to the game (the quick menu's Mouse mode still works)");
                _shortcutHeldLogged = true;
            }
            else
            {
                _shortcutHeldLogged = false;
                state.Toggle("View held and a stick clicked");
            }
        }
        if (state.On && !reading.Connected) Off("the controller went");
        if (state.Active)
        {
            double dt = _last is { } l ? (now - l).TotalSeconds : 0;
            mapper.Step(reading, dt, mouse);
        }
        else mapper.Release(mouse); // nothing held is sent nothing; a button down now waits to be let go
        _last = now;
        return state.On ? ActiveInterval : WatchInterval;
    }

    private void Off(string why)
    {
        mapper.Release(mouse);
        state.Set(false, why);
    }
}

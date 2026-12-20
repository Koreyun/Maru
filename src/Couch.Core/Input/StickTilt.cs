using T = Couch.Core.Design.DesignTokens;

namespace Couch.Core.Input;

/// <summary>How far the focused tile leans: -1 to 1 on each axis (right and up are positive).</summary>
public readonly record struct Tilt(double X, double Y)
{
    public static readonly Tilt None = new(0, 0);

    /// <summary>Too small to see: the tile can go back to having no tilt at all.</summary>
    public bool IsResting => Math.Abs(X) < T.Focus.TiltRestBelow && Math.Abs(Y) < T.Focus.TiltRestBelow;

    /// <summary>Degrees about the vertical axis (positive turns the right edge away) and about the horizontal axis.</summary>
    public double DegreesY => X * T.Focus.MaxTiltDegrees;
    public double DegreesX => -Y * T.Focus.MaxTiltDegrees;

    /// <summary>The parallax shift of the tile's highlight, in design pixels (it moves with the lean).</summary>
    public double ShiftX => X * T.Focus.TiltShift;
    public double ShiftY => -Y * T.Focus.TiltShift;

    /// <summary>
    /// Where the highlight's light has slid to, as a fraction of the tile (right and down
    /// positive): towards the stick, Focus.SheenTravel at full lean. The light moves further
    /// than the tile turns, which is what makes the lean read as glass catching a light.
    /// </summary>
    public double SheenX => X * T.Focus.SheenTravel;
    public double SheenY => -Y * T.Focus.SheenTravel;
}

/// <summary>
/// The "tilt" signal: the left stick's small deflection, before it is far enough to move focus,
/// as a gentle lean of the focused tile (tvOS's touch-surface tilt, from a stick). The dead
/// zone keeps a resting or slightly worn stick still; full lean is reached where the stick
/// starts to move focus; the value follows the stick smoothly (an exponential follow with the
/// TiltResponse time constant), so it never jitters. Pure: the caller passes readings and time.
/// </summary>
public sealed class StickTilt
{
    public Tilt Current { get; private set; } = Tilt.None;

    /// <summary>Where the lean is heading for this stick position (radial dead zone, then scaled to full at TiltFullAt).</summary>
    public static Tilt Target(short x, short y)
    {
        double nx = x / 32767.0, ny = y / 32767.0;
        double length = Math.Sqrt(nx * nx + ny * ny);
        if (length <= T.Focus.TiltDeadZone) return Tilt.None;
        double amount = Math.Min(1, (length - T.Focus.TiltDeadZone) / (T.Focus.TiltFullAt - T.Focus.TiltDeadZone));
        return new Tilt(Math.Clamp(nx / length * amount, -1, 1), Math.Clamp(ny / length * amount, -1, 1));
    }

    /// <summary>Moves the lean towards the stick's target over <paramref name="elapsed"/>.</summary>
    public Tilt Update(GamepadState state, TimeSpan elapsed)
    {
        var target = state.Connected ? Target(state.LeftX, state.LeftY) : Tilt.None;
        Current = Follow(Current, target, elapsed);
        return Current;
    }

    /// <summary>One step of the smooth follow: the gap shrinks by e^(-elapsed / TiltResponse).</summary>
    public static Tilt Follow(Tilt from, Tilt to, TimeSpan elapsed)
    {
        double k = 1 - Math.Exp(-Math.Max(0, elapsed.TotalMilliseconds) / T.Focus.TiltResponseMs);
        var next = new Tilt(from.X + (to.X - from.X) * k, from.Y + (to.Y - from.Y) * k);
        return to == Tilt.None && next.IsResting ? Tilt.None : next;
    }
}

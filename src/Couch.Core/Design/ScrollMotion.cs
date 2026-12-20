namespace Couch.Core.Design;

/// <summary>
/// Where a row or grid scrolls when focus moves in it. A row of tiles keeps the focused tile in
/// the first column, on the safe margin (<see cref="Leading"/>): the row glides under it and the
/// next tiles show only on the right (tvOS). A page or grid puts the focused item's centre at
/// an anchor a little above the middle (<see cref="Target"/>). Neither scrolls past its ends.
/// </summary>
public static class ScrollRule
{
    /// <summary>
    /// The scroll offset (0 to extent - viewport) that puts the item's left edge
    /// <paramref name="inset"/> from the viewport's left edge: the first tile never moves, every
    /// later one lands where the first one was.
    /// </summary>
    public static double Leading(double viewport, double extent, double itemStart, double inset)
    {
        double max = Math.Max(0, extent - viewport);
        return Math.Clamp(itemStart - inset, 0, max);
    }

    /// <summary>
    /// A row of same-size tiles (tvOS): the focused tile keeps the first column while there is
    /// more row to come; once the last tile is fully in view at the right, the row stops and focus
    /// moves across the tiles in view. The row only ever stops on a tile boundary (a whole tile in
    /// the first column), so no cut tile is left at the left edge; the end may leave less than one
    /// tile of room at the right.
    /// </summary>
    /// <param name="contentEnd">The last tile's right edge, in the row's scroll coordinates.</param>
    /// <param name="insetRight">Where the last tile may end: this far from the viewport's right edge.</param>
    /// <param name="pitch">A tile's width plus the gap: the distance between first columns.</param>
    public static double Row(double viewport, double itemStart, double inset, double contentEnd, double insetRight, double pitch)
    {
        double end = contentEnd + insetRight - viewport;           // where the last tile is just in view
        if (end <= 0) return 0;                                    // the whole row fits: it never moves
        double stop = pitch > 0 ? Math.Ceiling(end / pitch - 1e-9) * pitch : end; // the first tile boundary at or past it
        return Math.Clamp(itemStart - inset, 0, stop);
    }

    /// <summary>The scroll offset (0 to extent - viewport) that puts the item at the anchor.</summary>
    public static double Target(double viewport, double extent, double itemCentre, double anchor)
    {
        double max = Math.Max(0, extent - viewport);
        return Math.Clamp(itemCentre - anchor * viewport, 0, max);
    }

    /// <summary>
    /// A grid of covers scrolls by whole rows (tvOS): every offset it stops at is a multiple of
    /// the row pitch, so the top row in view always sits at the same spot under the header, never
    /// half cut and never leaving a row-sized gap (release candidate check, 1). It aims for the
    /// anchor (<see cref="Target"/>) rounded to the nearest row, then makes sure the focused row is
    /// wholly in view above <paramref name="footReserve"/> (the top wins if both cannot be), and
    /// never goes past the last whole-row stop.
    /// </summary>
    /// <param name="itemTop">The focused item's top in scroll coordinates (the first row's top is
    /// less than one pitch).</param>
    /// <param name="pitch">A row's height plus the gap between rows.</param>
    /// <param name="footReserve">Room kept at the viewport's foot (the hint bar's fade).</param>
    public static double GridRows(double viewport, double extent, double itemTop, double itemBottom, double anchor, double pitch, double footReserve)
    {
        if (pitch <= 0) return Target(viewport, extent, (itemTop + itemBottom) / 2, anchor);
        double max = Math.Max(0, extent - viewport);
        double last = Math.Floor(max / pitch + 1e-9) * pitch;
        double y = Math.Round(Target(viewport, extent, (itemTop + itemBottom) / 2, anchor) / pitch, MidpointRounding.AwayFromZero) * pitch;
        if (itemBottom > y + viewport - footReserve) y = Math.Ceiling((itemBottom - viewport + footReserve) / pitch - 1e-9) * pitch;
        if (itemTop < y) y = Math.Floor(itemTop / pitch + 1e-9) * pitch;
        return Math.Clamp(y, 0, last);
    }

    /// <summary>
    /// The room to keep under a grid's last row so it can stop on whole rows to its end: at least
    /// <paramref name="footReserve"/>, plus what makes (extent - viewport) a multiple of the pitch.
    /// <paramref name="content"/> is the grid's height from its top margin to its last row's foot.
    /// </summary>
    public static double GridFoot(double viewport, double content, double pitch, double footReserve)
    {
        double over = content + footReserve - viewport;
        if (pitch <= 0 || over <= 0) return footReserve;
        return footReserve + Math.Ceiling(over / pitch - 1e-9) * pitch - over;
    }
}

/// <summary>
/// The scroll's motion: a critically damped spring towards the target. One move looks like the
/// Scroll token's ease-out and settles within its duration, never overshooting; a new target
/// mid-glide (holding a direction) keeps the speed it has, so a long run is one smooth glide
/// instead of a stutter of restarts. Solved exactly per step, so slow frames never wobble.
/// </summary>
public sealed class ScrollFollower
{
    /// <summary>
    /// Stiffness from the token: 99.9 % of the way there after its duration, so even a long glide
    /// is within half a pixel by then and ends.
    /// </summary>
    private static readonly double Omega = 9.2 / DesignTokens.Motion.Scroll.Duration.TotalSeconds;

    public double Position { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; private set; }
    public bool Settled => Position == Target && Velocity == 0;

    public ScrollFollower(double position = 0)
    {
        Position = Target = position;
    }

    /// <summary>Glides to a new target from wherever it is, at the speed it has.</summary>
    public void SetTarget(double target)
    {
        Target = target;
        if (Math.Abs(Target - Position) < DesignTokens.Motion.ScrollMinDistance && Math.Abs(Velocity) < 1) Jump(target);
    }

    /// <summary>Puts it there at once (something else scrolled, or the page was just built).</summary>
    public void Jump(double position)
    {
        Position = Target = position;
        Velocity = 0;
    }

    /// <summary>Advances by <paramref name="elapsed"/>; returns the new position.</summary>
    public double Step(TimeSpan elapsed)
    {
        if (Settled) return Position;
        double t = Math.Max(0, elapsed.TotalSeconds);
        double e0 = Position - Target, v0 = Velocity;
        double decay = Math.Exp(-Omega * t);
        double e = (e0 + (v0 + Omega * e0) * t) * decay;
        double v = (v0 - Omega * (v0 + Omega * e0) * t) * decay;
        Position = Target + e;
        Velocity = v;
        // Within half a pixel: land, rather than creep the last of it one pixel per frame.
        if (Math.Abs(e) < 0.5) Jump(Target);
        return Position;
    }
}

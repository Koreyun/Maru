using System;
using System.Collections.Generic;

namespace Couch.Shell.Input;

/// <summary>A focusable thing's box, in the page's coordinates (design pixels).</summary>
public readonly record struct FocusRect(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>The part of this box inside the other one (empty when they do not meet).</summary>
    public FocusRect Intersect(FocusRect other)
    {
        double l = Math.Max(Left, other.Left), t = Math.Max(Top, other.Top);
        double r = Math.Min(Right, other.Right), b = Math.Min(Bottom, other.Bottom);
        return r <= l || b <= t ? new FocusRect(l, t, 0, 0) : new FocusRect(l, t, r - l, b - t);
    }
}

/// <summary>
/// The one movement rule for every screen (design system, "Focus"), tvOS-like:
/// <list type="number">
/// <item>Boxes lined up with the focused one across the direction of travel (its "beam": the
/// next tile in the row, the tile under it in the next row) win. The nearest such row or
/// column is the target line, so a move never skips a row.</item>
/// <item>On that line, the box best lined up with the anchor wins: the column (or row) the
/// travel started from, so going down through a short row and back up returns to the same
/// column, as on tvOS.</item>
/// <item>With nothing in the beam, a box within 45 degrees of the direction may be taken
/// (a button a little to the side).</item>
/// <item>Up and down may also fall back to the nearest line's closest box (a grid's partial last
/// row) when <c>sideways</c> is allowed; the host allows it only inside one list or grid.</item>
/// </list>
/// No wrap-around: at an edge the result is -1, and the host gives the edge bump.
/// </summary>
public static class FocusNavigator
{
    /// <summary>Weight of sideways distance against forward distance for boxes outside the beam.</summary>
    public const double SidewaysWeight = 2.0;

    /// <summary>Boxes closer than this (pixels) along the travel direction count as level with the focused one.</summary>
    public const double Tolerance = 0.5;

    /// <summary>Boxes whose near edges are within this of the nearest one's are on the same line (row or column).</summary>
    public const double LineTolerance = 8;

    /// <summary>The index of the box to move to, or -1 when nothing lies in that direction.</summary>
    public static int Next(FocusRect from, NavAction direction, IReadOnlyList<FocusRect> candidates) =>
        Next(from, direction, candidates, anchor: null, sideways: true);

    /// <param name="anchor">The cross-axis centre to line up with (x for up and down, y for left and right); null for the focused box's own.</param>
    /// <param name="sideways">Up and down may fall back to the nearest line's closest box.</param>
    /// <param name="inGrid">The candidates are one row or grid: left and right never leave the row diagonally.</param>
    public static int Next(FocusRect from, NavAction direction, IReadOnlyList<FocusRect> candidates, double? anchor, bool sideways, bool inGrid = false)
    {
        bool horizontal = direction is NavAction.Left or NavAction.Right;
        double line = anchor ?? (horizontal ? from.CenterY : from.CenterX);

        // 1. The nearest line that has a box in the beam.
        double nearestBeam = double.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (!Eligible(from, c, direction)) continue;
            var (major, minorGap) = Distances(from, c, direction);
            if (minorGap <= 0 && major < nearestBeam) nearestBeam = major;
        }
        if (nearestBeam < double.MaxValue)
        {
            // 2. On that line, the box best lined up with the anchor.
            return Best(candidates, i =>
            {
                var c = candidates[i];
                if (!Eligible(from, c, direction)) return null;
                var (major, _) = Distances(from, c, direction);
                if (major > nearestBeam + LineTolerance) return null;
                double offset = Math.Abs((horizontal ? c.CenterY : c.CenterX) - line);
                return (offset, major);
            });
        }

        // 3. Within 45 degrees, but never sideways out of a grid's row: Right from the last tile of a
        // partial last row is the grid's edge (a bump), not a jump up to the row above.
        if (horizontal && inGrid) return -1;
        int cone = Best(candidates, i =>
        {
            var c = candidates[i];
            if (!Eligible(from, c, direction)) return null;
            var (major, minorGap) = Distances(from, c, direction);
            if (minorGap > major) return null;
            return (major + SidewaysWeight * minorGap, 0);
        });
        if (cone >= 0 || horizontal || !sideways) return cone;

        // 4. Up and down inside one grid: the nearest line, then the closest box on it.
        double nearest = double.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
            if (Eligible(from, candidates[i], direction)) nearest = Math.Min(nearest, Distances(from, candidates[i], direction).Major);
        if (nearest == double.MaxValue) return -1;
        return Best(candidates, i =>
        {
            var c = candidates[i];
            if (!Eligible(from, c, direction)) return null;
            var (major, _) = Distances(from, c, direction);
            if (major > nearest + LineTolerance) return null;
            return (Math.Abs(c.CenterX - line), major);
        });
    }

    /// <summary>
    /// A page step (LT/RT): the box reached by moving in the direction until at least
    /// <paramref name="distance"/> has been covered, or the last one before the edge. -1 when
    /// nothing lies that way.
    /// </summary>
    public static int Page(FocusRect from, NavAction direction, IReadOnlyList<FocusRect> candidates, double distance)
    {
        int at = -1;
        var box = from;
        double anchor = direction is NavAction.Left or NavAction.Right ? from.CenterY : from.CenterX;
        for (int steps = 0; steps < candidates.Count; steps++)
        {
            int next = Next(box, direction, candidates, anchor, sideways: true);
            if (next < 0) break;
            at = next;
            box = candidates[next];
            double travelled = direction switch
            {
                NavAction.Down => box.CenterY - from.CenterY,
                NavAction.Up => from.CenterY - box.CenterY,
                NavAction.Right => box.CenterX - from.CenterX,
                _ => from.CenterX - box.CenterX,
            };
            if (travelled >= distance) break;
        }
        return at;
    }

    /// <summary>Where focus lands on a page with nothing focused yet: top-most, then left-most.</summary>
    public static int First(IReadOnlyList<FocusRect> candidates)
    {
        int best = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (best < 0) { best = i; continue; }
            var c = candidates[i];
            var b = candidates[best];
            if (c.Top < b.Top - Tolerance || (Math.Abs(c.Top - b.Top) <= Tolerance && c.Left < b.Left)) best = i;
        }
        return best;
    }

    private static int Best(IReadOnlyList<FocusRect> candidates, Func<int, (double, double)?> key)
    {
        int best = -1;
        (double, double) bestKey = default;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (key(i) is not { } k) continue;
            if (best < 0 || k.CompareTo(bestKey) < 0) { best = i; bestKey = k; }
        }
        return best;
    }

    private static bool Eligible(FocusRect from, FocusRect c, NavAction d) => c != from && !c.IsEmpty && InDirection(from, c, d);

    private static bool InDirection(FocusRect from, FocusRect c, NavAction d) => d switch
    {
        // The candidate's centre must be past ours, and it must not start behind our leading edge's opposite side.
        NavAction.Right => c.CenterX > from.CenterX + Tolerance && c.Right > from.Right - Tolerance,
        NavAction.Left => c.CenterX < from.CenterX - Tolerance && c.Left < from.Left + Tolerance,
        NavAction.Down => c.CenterY > from.CenterY + Tolerance && c.Bottom > from.Bottom - Tolerance,
        NavAction.Up => c.CenterY < from.CenterY - Tolerance && c.Top < from.Top + Tolerance,
        _ => false,
    };

    /// <summary>Forward gap between the edges (0 if they overlap) and sideways gap (0 if in the beam).</summary>
    private static (double Major, double MinorGap) Distances(FocusRect from, FocusRect c, NavAction d)
    {
        bool horizontal = d is NavAction.Left or NavAction.Right;
        double major = d switch
        {
            NavAction.Right => c.Left - from.Right,
            NavAction.Left => from.Left - c.Right,
            NavAction.Down => c.Top - from.Bottom,
            _ => from.Top - c.Bottom,
        };
        double minorGap = horizontal
            ? Math.Max(c.Top - from.Bottom, from.Top - c.Bottom)
            : Math.Max(c.Left - from.Right, from.Left - c.Right);
        return (Math.Max(0, major), Math.Max(0, minorGap));
    }
}

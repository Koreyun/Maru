using Couch.Core.Design;
using A = Couch.Core.Design.DesignTokens.ArtMode;

namespace Couch.Core.Idle;

/// <summary>Which bottom corner the clock and the picture's name sit in.</summary>
public enum ArtCorner { BottomLeft, BottomRight }

/// <summary>Where the corner text is: its corner, and how far it has drifted in from there (design pixels, inwards and up).</summary>
public readonly record struct ArtTextPlace(ArtCorner Corner, double In, double Up);

/// <summary>
/// What art mode shows at a moment, from the time since it came up: which picture, where the
/// pan has taken it, and where the corner text is. Pure, so the schedule (one picture every
/// <see cref="A.Hold"/>, the burn-in drift every <see cref="A.ShiftEvery"/>, sides swapped every
/// <see cref="A.CornerEvery"/>) is tested without a screen, and the shell only asks.
/// </summary>
public static class ArtModeLayout
{
    /// <summary>The picture shown at <paramref name="since"/> (counting from 0; the caller wraps it round its list).</summary>
    public static int SlideAt(TimeSpan since) => since <= TimeSpan.Zero ? 0 : (int)(since.Ticks / A.Hold.Ticks);

    /// <summary>How far into its turn the picture is (0 when it starts fading in).</summary>
    public static TimeSpan IntoSlide(TimeSpan since) => since <= TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromTicks(since.Ticks % A.Hold.Ticks);

    /// <summary>
    /// The pan's offset across the screen (design pixels, negative to the left): a picture
    /// travels <see cref="A.PanDistance"/> over its hold and its fade out, even pictures to the
    /// left and odd ones to the right, starting from the side it moves away from, so a picture
    /// never jumps and is never seen standing still.
    /// </summary>
    public static double PanOffset(int slide, TimeSpan into)
    {
        double span = A.Hold.TotalMilliseconds + A.CrossFade.Milliseconds;
        double t = Math.Clamp(into.TotalMilliseconds / span, 0, 1);
        double half = A.PanDistance / 2;
        return slide % 2 == 0 ? half - t * A.PanDistance : -half + t * A.PanDistance;
    }

    /// <summary>The pan's room on each side of the screen (design pixels): the zoom leaves this much picture past each edge.</summary>
    public static double PanRoom => (A.PanZoom - 1) * DesignTokens.ReferenceWidth / 2;

    /// <summary>
    /// The corner text against burn-in: one step every <see cref="A.ShiftEvery"/> along a small
    /// grid (<see cref="A.ShiftColumns"/> by <see cref="A.ShiftRows"/>, <see cref="A.ShiftStep"/>
    /// apart), back and forth row by row so each move is one step, and to the other bottom corner
    /// every <see cref="A.CornerEvery"/>. The words are never in one place for longer than a step.
    /// </summary>
    public static ArtTextPlace TextAt(TimeSpan since)
    {
        long step = since <= TimeSpan.Zero ? 0 : since.Ticks / A.ShiftEvery.Ticks;
        long perCorner = A.CornerEvery.Ticks / A.ShiftEvery.Ticks;
        var corner = (step / perCorner) % 2 == 0 ? ArtCorner.BottomLeft : ArtCorner.BottomRight;
        int cells = A.ShiftColumns * A.ShiftRows;
        // There and back along the cells (0 1 2 3 4 5 4 3 2 1 0 ...), so every move is one cell.
        int period = 2 * (cells - 1);
        int k = (int)(step % period);
        int cell = k < cells ? k : period - k;
        int row = cell / A.ShiftColumns;
        int col = row % 2 == 0 ? cell % A.ShiftColumns : A.ShiftColumns - 1 - cell % A.ShiftColumns;
        return new(corner, col * A.ShiftStep, row * A.ShiftStep);
    }

    /// <summary>The farthest the drift takes the words in from their corner, each way.</summary>
    public static (double In, double Up) MaxDrift => ((A.ShiftColumns - 1) * A.ShiftStep, (A.ShiftRows - 1) * A.ShiftStep);

    /// <summary>The next moment anything about the text changes (a drift step or the clock's minute; both are on the minute).</summary>
    public static TimeSpan NextTextChange(TimeSpan since) =>
        TimeSpan.FromTicks(A.ShiftEvery.Ticks - (since <= TimeSpan.Zero ? 0 : since.Ticks % A.ShiftEvery.Ticks));

    /// <summary>
    /// What art mode costs in drawn frames a minute, at a display rate: the pan's steps, each
    /// cross-fade drawn at the display's rate, the minute's text change. Nothing is drawn while
    /// the TV is off, and only the text with reduced motion (no pan) and between fades.
    /// </summary>
    public static double FramesPerMinute(double displayHz, bool pan = true)
    {
        double slidesPerMinute = 60 / A.Hold.TotalSeconds;
        double fades = slidesPerMinute * A.CrossFade.Milliseconds / 1000 * displayHz;
        double panSteps = pan ? 60 * A.PanFramesPerSecond : 0;
        return panSteps + fades + 1;
    }

    /// <summary>Picks the pictures for a turn: up to <see cref="A.MaxSlides"/>, shuffled by the day (the same order all day), never the same twice in a row.</summary>
    public static IReadOnlyList<T> Order<T>(IReadOnlyList<T> all, DateOnly day)
    {
        var list = all.ToList();
        var random = new Random(day.DayNumber);
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list.Take(A.MaxSlides).ToList();
    }
}

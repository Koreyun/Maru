using Avalonia;
using Avalonia.Media;

namespace Couch.Shell.Design;

/// <summary>Opacity masks for soft edges (only their alpha counts), built where colours may be named.</summary>
public static class FadeMasks
{
    /// <summary>
    /// A vertical mask for something <paramref name="height"/> high: clear at the top fading in over
    /// <paramref name="top"/>, opaque, then fading out over <paramref name="bottom"/> at the foot.
    /// </summary>
    public static IBrush Vertical(double height, double top, double bottom)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        };
        if (top > 0)
        {
            brush.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
            brush.GradientStops.Add(new GradientStop(Colors.Black, System.Math.Min(0.5, top / height)));
        }
        else brush.GradientStops.Add(new GradientStop(Colors.Black, 0));
        brush.GradientStops.Add(new GradientStop(Colors.Black, System.Math.Max(0.5, 1 - bottom / height)));
        brush.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        return brush;
    }
}

using System;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design;

/// <summary>
/// The risen cover's transforms (DesignTokens.Floor), for {x:Static} in Floor.axaml. They move on
/// the one FocusMove spring every control's lift uses (Theme.axaml); nothing here has its own timing.
/// </summary>
public static class FloorMotion
{
    /// <summary>A cover on Home's floor, and on a Games shelf, risen.</summary>
    public static readonly ITransform HomeRise = Scale(T.Floor.Home.Rise);
    public static readonly ITransform ShelfRise = Scale(T.Floor.Shelf.Rise);

    /// <summary>Pressed: pushed back by as much as every other control is (the lift's own share).</summary>
    public static readonly ITransform HomePress = Scale(T.Floor.Home.Rise * T.Focus.PressScale / T.Focus.Scale);
    public static readonly ITransform ShelfPress = Scale(T.Floor.Shelf.Rise * T.Focus.PressScale / T.Focus.Scale);

    /// <summary>A slide sideways by this many design pixels.</summary>
    public static ITransform Slide(double x) => TransformOperations.Parse(FormattableString.Invariant($"translateX({x}px)"));

    /// <summary>To a place on a page of floors.</summary>
    public static ITransform SlideTo(double x, double y) => TransformOperations.Parse(FormattableString.Invariant($"translate({x}px, {y}px)"));

    private static ITransform Scale(double s) => TransformOperations.Parse(FormattableString.Invariant($"scale({s})"));
}

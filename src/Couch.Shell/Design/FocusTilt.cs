using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Couch.Core.Input;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design;

/// <summary>
/// The focused tile leans gently towards the left stick (Core StickTilt: dead zone, full
/// lean where the stick starts moving focus, smooth follow). The lean is a small perspective
/// turn (Focus.MaxTiltDegrees) plus a shift of a few pixels (Focus.TiltShift), on the
/// control's template, so the focus lift's own scale and transitions are untouched. A control
/// that loses focus settles back on its own. Setting FocusTilt switches it off.
/// Only tiles lean (<see cref="Leans"/>). Buttons, chips, keys and rows sit in a line with
/// their neighbours, and a lean (the shift is 6 px down with the stick held down, 12 on the
/// 4K TV, plus the turn) put the focused Play visibly lower than Details on the TV: focus on those
/// changes only fill, shadow and the centred scale.
/// </summary>
public static class FocusTilt
{
    private static readonly Dictionary<Visual, Tilt> Leaning = new();
    private static readonly Dictionary<Visual, LinearGradientBrush> Sheens = new();
    private static bool _enabled = true;
    private static TimeSpan _last = TimeSpan.MinValue;

    public static bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value) foreach (var v in Leaning.Keys.ToList()) Lean(v, Tilt.None);
        }
    }

    /// <summary>One controller reading (the host polls about 60 times a second).</summary>
    public static void Update(TopLevel top, GamepadState state, TimeSpan now)
    {
        var dt = _last == TimeSpan.MinValue ? TimeSpan.FromMilliseconds(16) : now - _last;
        _last = now;
        if (dt > TimeSpan.FromMilliseconds(100)) dt = TimeSpan.FromMilliseconds(100);
        if (!_enabled) return;

        var focused = top.FocusManager?.GetFocusedElement() is CouchPressable p && Leans(p) ? p : null;
        var target = state.Connected ? StickTilt.Target(state.LeftX, state.LeftY) : Tilt.None;
        foreach (var v in Leaning.Keys.ToList())
            if (!ReferenceEquals(v, focused)) Lean(v, StickTilt.Follow(Leaning[v], Tilt.None, dt));
        if (focused is null) return;
        var now0 = Leaning.TryGetValue(focused, out var t) ? t : Tilt.None;
        if (now0 == Tilt.None && target == Tilt.None) return;
        Lean(focused, StickTilt.Follow(now0, target, dt));
    }

    /// <summary>Whether a focused control leans with the stick: tiles (art) only, never a control in
    /// a row of buttons.</summary>
    public static bool Leans(Visual control) => control is CouchTile;

    /// <summary>Shows a lean on a control (the gallery uses it to show the look without a stick).</summary>

    public static void Lean(Visual control, Tilt tilt)
    {
        if (control.GetVisualChildren().FirstOrDefault() is not Visual root) return;
        var specular = root.GetVisualChildren().OfType<Border>().FirstOrDefault(b => b.Name == "PART_Specular");
        if (tilt == Tilt.None || tilt.IsResting)
        {
            root.RenderTransform = null;
            Leaning.Remove(control);
            if (Sheens.Remove(control)) specular?.ClearValue(Border.BackgroundProperty);
            return;
        }
        Leaning[control] = tilt;
        if (specular is not null) Sheen(control, specular, tilt);
        root.RenderTransformOrigin = RelativePoint.Center;
        root.RenderTransform = new TransformGroup
        {
            Children =
            {
                new Rotate3DTransform(tilt.DegreesX, tilt.DegreesY, 0, 0, 0, 0, T.Focus.TiltDepth),
                new TranslateTransform(tilt.ShiftX, tilt.ShiftY),
            },
        };
    }

    /// <summary>
    /// The highlight follows the lean: the SpecularBrush's light, slid towards the stick by the
    /// tilt's SheenX/SheenY. One brush per leaning tile, moved in place each reading (nothing is
    /// made per frame); the template's own brush comes back when the tile settles.
    /// </summary>
    private static void Sheen(Visual control, Border specular, Tilt tilt)
    {
        if (!Sheens.TryGetValue(control, out var brush))
        {
            if (specular.FindResource("SpecularBrush") is not LinearGradientBrush source) return;
            brush = new LinearGradientBrush { GradientStops = [.. source.GradientStops.Select(s => new GradientStop(s.Color, s.Offset))] };
            Sheens[control] = brush;
            specular.Background = brush;
        }
        // SpecularBrush runs from the top-left corner to (0.75, 1) (DesignResources); slide both ends.
        brush.StartPoint = new RelativePoint(tilt.SheenX, tilt.SheenY, RelativeUnit.Relative);
        brush.EndPoint = new RelativePoint(0.75 + tilt.SheenX, 1 + tilt.SheenY, RelativeUnit.Relative);
    }
}

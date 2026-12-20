using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Couch.Shell.Design.Controls;

namespace Couch.Shell.Design;

/// <summary>
/// Reduced motion's styles (setting ReduceMotion): added after Theme.axaml while the setting is
/// on, so they win over its transitions. The lift lands at once (no FocusMove spring), its
/// fill, words, shadow and highlight cross-fade with ReducedFade, a toggle's knob jumps, and dialogs and
/// toasts only fade (no growth from OpenScaleFrom). Removed again when the setting goes off.
/// </summary>
public static class ReducedMotionStyles
{
    public static Styles Create()
    {
        var fade = CouchMotion.ReducedFadeTime;
        var ease = CouchMotion.ReducedFadeEasing;
        return
        [
            // The lift lands at once; the fill and words still cross-fade (a fade is not motion).
            new Style(x => x.Is<CouchPressable>())
            {
                Setters =
                {
                    new Setter(Animatable.TransitionsProperty, new Transitions
                    {
                        new BrushTransition { Property = TemplatedControl.BackgroundProperty, Duration = fade, Easing = ease },
                        new BrushTransition { Property = TemplatedControl.ForegroundProperty, Duration = fade, Easing = ease },
                    }),
                },
            },
            new Style(x => x.Is<CouchPressable>().Template().OfType<Border>().Name("PART_Surface"))
            {
                Setters = { new Setter(Animatable.TransitionsProperty, new Transitions { new BoxShadowsTransition { Property = Border.BoxShadowProperty, Duration = fade, Easing = ease } }) },
            },
            new Style(x => x.Is<CouchPressable>().Template().OfType<Border>().Name("PART_Specular"))
            {
                Setters = { new Setter(Animatable.TransitionsProperty, new Transitions { new DoubleTransition { Property = Avalonia.Visual.OpacityProperty, Duration = fade, Easing = ease } }) },
            },
            new Style(x => x.Is<CouchPressable>().Template().OfType<Border>().Name("PART_Sill"))
            {
                Setters = { new Setter(Animatable.TransitionsProperty, new Transitions { new DoubleTransition { Property = Avalonia.Visual.OpacityProperty, Duration = fade, Easing = ease } }) },
            },
            new Style(x => x.OfType<CouchToggleRow>().Template().OfType<Border>().Name("PART_Knob"))
            {
                Setters = { new Setter(Animatable.TransitionsProperty, new Transitions { new BrushTransition { Property = Border.BackgroundProperty, Duration = fade, Easing = ease } }) },
            },
            new Style(x => x.OfType<CouchToggleRow>().Template().OfType<Border>().Name("PART_Track"))
            {
                Setters = { new Setter(Animatable.TransitionsProperty, new Transitions { new BrushTransition { Property = Border.BackgroundProperty, Duration = fade, Easing = ease } }) },
            },
            new Style(x => x.Is<CouchSurface>())
            {
                Setters = { new Setter(Avalonia.Visual.RenderTransformProperty, CouchMotion.Rest) },
            },
        ];
    }
}

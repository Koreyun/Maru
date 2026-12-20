using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Couch.Core.Design;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design;

/// <summary>An Avalonia easing that is exactly the design token's curve (Core computes it).</summary>
public sealed class CouchEasing(T.Easing kind) : Easing
{
    public T.Easing Kind { get; } = kind;
    public override double Ease(double progress) => T.Motion.Evaluate(Kind, progress);
}

/// <summary>
/// The motion tokens as Avalonia values, for {x:Static} in XAML (transitions are not in the
/// resource tree, so they cannot use resources). Nothing else may define a duration or curve.
/// </summary>
public static class CouchMotion
{
    /// <summary>
    /// Reduced motion (setting ReduceMotion, applied by ShellAccessibility): every motion below
    /// that code asks for is the short ReducedFade cross-fade, nothing slides, grows, springs or
    /// tilts, and scrolls land at once. The XAML transitions are replaced by ReducedMotionStyles.
    /// </summary>
    public static bool Reduced { get; set; }

    private static AccessibilityLook Look => Reduced ? new AccessibilityLook(ReduceMotion: true) : AccessibilityLook.Standard;

    /// <summary>A token as the look has it now (ReducedFade's length and curve with reduced motion).</summary>
    public static T.MotionToken Token(T.MotionToken token) => Look.Motion(token);

    /// <summary>The XAML's focus-move timing: the token itself, for {x:Static} (ReducedMotionStyles replaces it when reduced).</summary>
    public static TimeSpan FocusMoveTime => T.Motion.FocusMove.Duration;
    public static TimeSpan PageChangeTime => Token(T.Motion.PageChange).Duration;
    public static TimeSpan OpenTime => Token(T.Motion.Open).Duration;
    public static TimeSpan CloseTime => Token(T.Motion.Close).Duration;
    public static TimeSpan ScrimInTime => Token(T.Motion.ScrimIn).Duration;
    public static TimeSpan LoadingInTime => T.Motion.LoadingIn.Duration;
    public static TimeSpan LoadingOutTime => T.Motion.LoadingOut.Duration;
    public static TimeSpan ReducedFadeTime => T.Accessibility.ReducedFade.Duration;

    public static readonly Easing FocusMoveEasing = For(T.Motion.FocusMove);

    /// <summary>A focused control's fill and text (and a toggle's track) changing colour: as long as the lift, eased, never sprung.</summary>
    public static TimeSpan FocusFillTime => T.Motion.FocusFill.Duration;
    public static readonly Easing FocusFillEasing = For(T.Motion.FocusFill);

    /// <summary>The press dip (no dip with reduced motion: FocusFeedback.Press checks).</summary>
    public static TimeSpan PressTime => T.Motion.Press.Duration;

    /// <summary>Tile art arriving late fades in over its placeholder.</summary>
    public static TimeSpan ArtInTime => Token(T.Motion.ArtIn).Duration;
    private static readonly Easing ArtInFull = For(T.Motion.ArtIn);
    public static Easing ArtInEasing => Reduced ? ReducedFadeEasing : ArtInFull;

    /// <summary>A progress line easing to its new value.</summary>
    public static TimeSpan ProgressTime => Token(T.Motion.Progress).Duration;
    public static T.MotionToken ProgressToken => Token(T.Motion.Progress);

    /// <summary>
    /// Something that only fades (the hint bar, the player's overlay parts): the Open or Close
    /// length with an ease, never the spring. A spring on opacity overshoots past fully shown
    /// and dips back, which reads as a flicker on the TV; the spring belongs to things that move.
    /// </summary>
    public static Transitions FadeIn() =>
        [new DoubleTransition { Property = Visual.OpacityProperty, Duration = OpenTime, Easing = PageChangeEasing }];

    /// <summary>
    /// Another motion takes over from where this one has come to. Putting other transitions on a control
    /// ends the ones still running at once, at their end: a lamp on its way jumped to its cover on every
    /// step of a held move, and a menu closed while it opened showed whole for one frame first.
    /// </summary>
    public static void TakeOver(Avalonia.Controls.Control c, Transitions? next)
    {
        double opacity = c.Opacity;
        var transform = c.RenderTransform;
        c.Transitions = null;
        if (c.Opacity != opacity) c.SetCurrentValue(Visual.OpacityProperty, opacity);
        if (!ReferenceEquals(c.RenderTransform, transform)) c.SetCurrentValue(Visual.RenderTransformProperty, transform);
        c.Transitions = next;
    }

    /// <summary>
    /// What stands here now is something else (the next shelf, the next step): it fades up from nothing
    /// where the last one stood, over <see cref="FadeIn"/>. Nothing to move, and never two at once.
    /// </summary>
    public static void Arrive(Avalonia.Controls.Control c)
    {
        c.Transitions = null;
        c.Opacity = 0;
        c.Transitions = FadeIn();
        c.Opacity = 1;
    }

    private static readonly Easing PageBackFull = For(T.Motion.PageBack), PageChangeFull = For(T.Motion.PageChange), OpenFull = For(T.Motion.Open), CloseFull = For(T.Motion.Close);
    public static readonly Easing ReducedFadeEasing = For(T.Accessibility.ReducedFade);
    public static Easing PageChangeEasing => Reduced ? ReducedFadeEasing : PageChangeFull;
    public static Easing OpenEasing => Reduced ? ReducedFadeEasing : OpenFull;
    public static Easing CloseEasing => Reduced ? ReducedFadeEasing : CloseFull;
    private static readonly Easing ScrimInFull = For(T.Motion.ScrimIn);
    public static Easing ScrimInEasing => Reduced ? ReducedFadeEasing : ScrimInFull;

    /// <summary>The lift of a focused control, and of a focused wide control (rows).</summary>
    public static readonly ITransform Rest = TransformOperations.Parse("scale(1)");
    public static readonly ITransform Lift = TransformOperations.Parse(FormattableString.Invariant($"scale({T.Focus.Scale})"));
    public static readonly ITransform WideLift = TransformOperations.Parse(FormattableString.Invariant($"scale({T.Focus.WideScale})"));

    /// <summary>The press: the lifted control pushed back towards the page (Focus.PressScale).</summary>
    public static readonly ITransform Press = TransformOperations.Parse(FormattableString.Invariant($"scale({T.Focus.PressScale})"));

    /// <summary>A toggle's knob, off (left) and on (moved right by ToggleTravel).</summary>
    public static readonly ITransform KnobOff = TransformOperations.Parse("translateX(0px)");
    public static readonly ITransform KnobOn = TransformOperations.Parse(FormattableString.Invariant($"translateX({T.Size.ToggleTravel}px)"));

    /// <summary>A surface before it has opened (and after it has closed).</summary>
    public static readonly ITransform Closed = TransformOperations.Parse(FormattableString.Invariant($"scale({T.Motion.OpenScaleFrom})"));

    public static Easing For(T.MotionToken token) => new CouchEasing(token.Easing);

    public static TimeSpan ArtworkChangeTime => Token(T.Motion.ArtworkChange).Duration;

    /// <summary>The shelf's ambient preview fading in (it never plays with reduced motion, so no reduced form).</summary>
    public static TimeSpan PreviewFadeInTime => T.Preview.FadeIn.Duration;
    public static readonly Easing PreviewFadeInEasing = For(T.Preview.FadeIn);
    public static TimeSpan ScrollTime => Token(T.Motion.Scroll).Duration;
    public static TimeSpan SwapTime => Token(T.Motion.Swap).Duration;
    public static readonly Easing SwapEasing = For(T.Motion.Swap);

    /// <summary>The living hero's push (visual upgrade 10): never reduced, it simply does not run with Reduce motion.</summary>
    public static TimeSpan HeroPushTime => T.Motion.HeroPush.Duration;
    public static readonly Easing HeroPushEasing = For(T.Motion.HeroPush);

    /// <summary>A surface grows from this scale as it opens: 1 (no growth) with reduced motion.</summary>
    public static double OpenScaleFrom => Reduced ? 1 : T.Motion.OpenScaleFrom;

    /// <summary>
    /// A swap in one place: the outgoing part fades out over Swap; the incoming one waits for it,
    /// then fades in over the rest of the Scroll motion. Never both at once (no double exposure).
    /// </summary>
    public static Transitions SwapOut() =>
        [new DoubleTransition { Property = Visual.OpacityProperty, Duration = SwapTime, Easing = SwapEasing }];

    public static Transitions SwapIn() =>
        [new DoubleTransition { Property = Visual.OpacityProperty, Delay = SwapTime, Duration = Reduced ? SwapTime : ScrollTime - SwapTime, Easing = ScrollEasing }];
    private static readonly Easing ScrollFull = For(T.Motion.Scroll), ArtworkFull = For(T.Motion.ArtworkChange);
    public static Easing ScrollEasing => Reduced ? ReducedFadeEasing : ScrollFull;
    public static Easing ArtworkChangeEasing => Reduced ? ReducedFadeEasing : ArtworkFull;

    /// <summary>
    /// The one page change, used by every page host (the shell's frame, the gallery): the
    /// PageChange token's cross-fade, in place. The transition reads <see cref="Reduced"/>
    /// each time it runs (a shorter cross-fade).
    /// </summary>
    public static Avalonia.Animation.IPageTransition PageTransition() =>
        new Host.PageFadeTransition(T.Motion.PageChange.Duration, PageChangeFull, T.Motion.PageBack.Duration, PageBackFull);
}

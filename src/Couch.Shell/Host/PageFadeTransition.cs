using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;

namespace Couch.Shell.Host;

/// <summary>
/// The page change: the new page fades in over the old one, in place, and the old one goes once
/// the new one is whole. Nothing grows or slides: every page is opaque (ScreenCanvas), so a page
/// settling from a slightly smaller size showed its own edges, a box growing on the screen
/// (seen on a TV, 2026-12-15); in place, the tabs and everything else two pages share stand still and
/// only what differs changes. The old page never fades under the new one: both fading went
/// nearly black between them (2026-12-14).
/// The fade is stepped frame by frame, at most <see cref="MaxStep"/> a frame: a slow frame (the new
/// page's art arriving at 4K) holds it for a moment instead of making it jump ahead.
/// Going back may have its own, quicker length and curve: the page comes back while the press is felt.
/// </summary>
public sealed class PageFadeTransition(TimeSpan duration, Easing? easing = null, TimeSpan? backDuration = null, Easing? backEasing = null) : IPageTransition
{
    /// <summary>What the next change will do: its length and curve; with reduced motion
    /// (CouchMotion.Reduced, read each time) the short ReducedFade.</summary>
    public (TimeSpan Duration, Easing Easing) Plan => Design.CouchMotion.Reduced
        ? (Design.CouchMotion.ReducedFadeTime, Design.CouchMotion.ReducedFadeEasing)
        : (duration, easing ?? new CubicEaseOut());

    /// <summary>The most the fade moves on in one frame (two frames at 60 Hz).</summary>
    internal static readonly TimeSpan MaxStep = TimeSpan.FromMilliseconds(34);

    /// <summary>The new page's strength while its first frame is drawn over the old one: all but unseen.</summary>
    internal const double FirstFrameOpacity = 0.01;

    public async Task Start(Visual? from, Visual? to, bool forward, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return;
        var (length, ease) = Plan;
        if (!forward && !Design.CouchMotion.Reduced) (length, ease) = (backDuration ?? length, backEasing ?? ease);
        if (from is not null)
        {
            from.ZIndex = 0;
            // Whole underneath, also when its own fade in was cut short by this change (LB/RB
            // pressed quickly): left at that strength, the black behind it showed through.
            if (to is not null) from.Opacity = 1;
        }
        if (to is not null)
        {
            to.ZIndex = 1;
            // Drawn, all but unseen, before the fade's clock starts: a page's first frame at 4K (its
            // layout, its art going to the GPU) can take 100 ms or more.
            to.Opacity = FirstFrameOpacity;
            to.IsVisible = true;
            await NextFrame(to);
            await NextFrame(to);
            await Fade(to, FirstFrameOpacity, 1, length, ease, cancellationToken);
        }
        else if (from is not null) await Fade(from, 1, 0, length, ease, cancellationToken);
        if (cancellationToken.IsCancellationRequested) return;
        if (from is not null)
        {
            from.IsVisible = false;
            from.Opacity = 1;
        }
    }

    private static async Task Fade(Visual v, double start, double end, TimeSpan length, Easing ease, CancellationToken ct)
    {
        var elapsed = TimeSpan.Zero;
        long last = Stopwatch.GetTimestamp();
        while (!ct.IsCancellationRequested)
        {
            // No window to draw in: it lands at once.
            if (elapsed >= length || TopLevel.GetTopLevel(v) is null) { v.Opacity = end; return; }
            v.Opacity = start + (end - start) * Math.Clamp(ease.Ease(elapsed / length), 0, 1);
            await NextFrame(v);
            long now = Stopwatch.GetTimestamp();
            var step = Stopwatch.GetElapsedTime(last, now);
            elapsed += step < MaxStep ? step : MaxStep;
            last = now;
        }
    }

    /// <summary>The next frame of the page's window. Never stuck: one that stops drawing (hidden,
    /// minimized) lets the change finish.</summary>
    private static async Task NextFrame(Visual v)
    {
        if (TopLevel.GetTopLevel(v) is not { } top) return;
        var drawn = new TaskCompletionSource();
        top.RequestAnimationFrame(_ => drawn.TrySetResult());
        await Task.WhenAny(drawn.Task, Task.Delay(100));
    }
}

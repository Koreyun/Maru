using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Couch.Core.Design;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// Smooth scrolling that follows focus, for every row and grid: when a control gets focus,
/// each scroller around it glides (Core ScrollFollower, the Scroll motion token). A row keeps
/// the focused tile in the first column, on the safe margin (ScrollRule.Leading, tvOS); a page
/// or grid puts its centre a little above the middle (ScrollRule.Target). Never past either
/// end. A scroller marked <see cref="SetManaged"/> is moved by its owner instead (HeroRows).
/// Replaces Avalonia's jump-into-view.
/// </summary>
public static class FocusScroller
{
    private static readonly ConditionalWeakTable<ScrollViewer, Glide> Glides = new();

    /// <summary>The page's own layout moves this scroller's vertical offset (Host/HeroRows); focus does not.</summary>
    public static readonly AttachedProperty<bool> ManagedProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, bool>("Managed", typeof(FocusScroller));

    public static void SetManaged(ScrollViewer sv, bool value) => sv.SetValue(ManagedProperty, value);
    public static bool GetManaged(ScrollViewer sv) => sv.GetValue(ManagedProperty);

    /// <summary>A grid of covers (PageParts.GridAboveHints): it stops only on whole rows (ScrollRule.GridRows).</summary>
    public static readonly AttachedProperty<bool> RowSnapProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, bool>("RowSnap", typeof(FocusScroller));

    public static void SetRowSnap(ScrollViewer sv, bool value) => sv.SetValue(RowSnapProperty, value);
    public static bool GetRowSnap(ScrollViewer sv) => sv.GetValue(RowSnapProperty);

    /// <summary>
    /// The row pitch of a row-snapping grid (its first tile's height plus the panel's row gap) or
    /// list of same-height rows (a show's episodes: the first row's height plus the list's spacing),
    /// or 0 when the scroller does not snap or holds nothing laid out yet.
    /// </summary>
    public static double RowPitch(ScrollViewer sv) => !GetRowSnap(sv) ? 0 : sv.Content switch
    {
        WrapPanel { Children.Count: > 0 } grid when grid.Children[0].Bounds.Height > 0 => grid.Children[0].Bounds.Height + grid.LineSpacing,
        StackPanel { Orientation: Avalonia.Layout.Orientation.Vertical, Children.Count: > 0 } list when list.Children[0].Bounds.Height > 0 => list.Children[0].Bounds.Height + list.Spacing,
        _ => 0,
    };

    /// <summary>
    /// The room a snapping scroller keeps under the focused row: a grid of covers runs on under the
    /// hint bar and keeps its fade clear; a list already ends above the bar, so only the lift's room.
    /// </summary>
    public static double FootReserve(ScrollViewer sv) => sv.Content is WrapPanel ? T.Size.HintBarFade : T.Space.L;

    /// <summary>Off for screenshots: scrolls land at once.</summary>
    public static bool Animate { get; set; } = true;

    /// <summary>
    /// How fast motion time runs (1 = real time). Tests slow it right down to press while a glide
    /// (and HeroRows' shelf) is still on its way; nothing else changes it.
    /// </summary>
    public static double TimeScale { get; set; } = 1;

    /// <summary>
    /// Tests only: every animation frame advances the glides (and HeroRows' shelf) by exactly this
    /// much motion time, whatever the clock says, so "mid-glide" is the same on every run.
    /// </summary>
    public static TimeSpan? FixedFrame { get; set; }

    /// <summary>The motion time one animation frame advances by.</summary>
    internal static TimeSpan FrameStep(TimeSpan measured) =>
        (FixedFrame ?? (measured > TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : measured)) * TimeScale;

    /// <summary>
    /// Where the scroller is going: the glide's target while it glides, else where it is. Focus
    /// is worked out from here (FocusController.LayoutBox), so a quick press never depends on how
    /// far a glide has got.
    /// </summary>
    public static Vector TargetOffset(ScrollViewer sv) =>
        Glides.TryGetValue(sv, out var g) && g.Running ? g.Target : sv.Offset;

    /// <summary>Makes every scroller on the page follow focus this way.</summary>
    public static void Attach(Control page)
    {
        ScrollViewer.SetBringIntoViewOnFocusChange(page, false);
        page.AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (e.Source is Control c && !ReferenceEquals(c, page)) ScrollTo(c);
        });
    }

    /// <summary>Scrolls every scroller around the control so it sits at its anchor.</summary>
    public static void ScrollTo(Control control)
    {
        foreach (var sv in control.GetVisualAncestors().OfType<ScrollViewer>())
        {
            if (sv.Content is not Visual content || GetManaged(sv)) continue;
            // Layout positions (no lift, no tilt): the lift scales about the centre, so neither moves while lifting.
            if (Host.FocusController.LayoutBox(control, content) is not { } box) continue;
            double x = sv.Offset.X, y = sv.Offset.Y;
            if (sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
            {
                // A row: the focused tile's left edge where the first tile's is, until the last tile
                // is in view (ScrollRule.Row). The row's start is the content's own margin, plus its
                // padding when the content is a Border (search results); its tiles are the panel's.
                double margin = content is Avalonia.Layout.Layoutable l ? l.Margin.Left : 0;
                double inset = margin + (content is Border b ? b.Padding.Left : 0);
                var panel = (content as Border)?.Child as StackPanel ?? (content as Design.Controls.IRowContent)?.Row ?? content as StackPanel;
                if (panel is { Children.Count: > 0 } && FocusController.LayoutBox(panel.Children[^1], content) is { } last)
                {
                    double pitch = control.Bounds.Width + panel.Spacing;
                    x = ScrollRule.Row(sv.Viewport.Width, box.Left + margin, inset, last.Right + margin, T.SafeArea.Horizontal, pitch);
                }
                else x = ScrollRule.Leading(sv.Viewport.Width, sv.Extent.Width, box.Left + margin, inset);
            }
            if (sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
            {
                // A grid of covers (or a list of same-height rows) stops on whole rows: the top row
                // always sits under the header, never cut.
                double rowPitch = RowPitch(sv);
                double top = content is Avalonia.Layout.Layoutable g ? g.Margin.Top : 0;
                y = rowPitch > 0
                    ? ScrollRule.GridRows(sv.Viewport.Height, sv.Extent.Height, box.Top + top, box.Bottom + top, T.Motion.ScrollAnchorVertical, rowPitch, FootReserve(sv))
                    : ScrollRule.Target(sv.Viewport.Height, sv.Extent.Height, box.CenterY, T.Motion.ScrollAnchorVertical);
            }
            GlideTo(sv, x, y);
        }
    }

    /// <summary>
    /// Follows the focused control again when the list itself gets shorter or taller: a help line that
    /// wraps to one more line under it left the last row half under the edge's fade.
    /// </summary>
    public static void FollowResize(ScrollViewer sv) => sv.SizeChanged += (_, e) =>
    {
        if (e.HeightChanged && TopLevel.GetTopLevel(sv)?.FocusManager?.GetFocusedElement() is Control c && sv.IsVisualAncestorOf(c)) ScrollTo(c);
    };

    /// <summary>Glides the scroller to this offset with the Scroll motion (jumps when not animating).</summary>
    public static void GlideTo(ScrollViewer sv, double x, double y) => Glides.GetValue(sv, s => new Glide(s)).GoTo(x, y);

    /// <summary>
    /// Puts the scroller at its start at once, stopping a glide on its way: for new content in the
    /// same scroller (another settings group, another search), which must not open part way down
    /// because the old content was left there.
    /// </summary>
    public static void ToStart(ScrollViewer sv)
    {
        if (Glides.TryGetValue(sv, out var g)) g.Stop();
        sv.Offset = default;
    }

    /// <summary>True while any scroller is still gliding (the frame-time measurement waits on it).</summary>
    public static int Gliding { get; private set; }

    private sealed class Glide(ScrollViewer sv)
    {
        private readonly ScrollFollower _x = new(), _y = new();
        private bool _running;
        private bool _stopped;
        private TimeSpan _last;

        /// <summary>Ends the glide where it is; the frame already asked for does nothing.</summary>
        public void Stop()
        {
            if (_running) _stopped = true;
        }

        public bool Running => _running && !_stopped;
        public Vector Target => new(_x.Target, _y.Target);

        public void GoTo(double x, double y)
        {
            if (!Running)
            {
                _x.Jump(sv.Offset.X);
                _y.Jump(sv.Offset.Y);
            }
            // Reduced motion (CouchMotion.Reduced): scrolls land at once, never glide.
            if (!Animate || Design.CouchMotion.Reduced || TopLevel.GetTopLevel(sv) is not { } top)
            {
                _x.Jump(x);
                _y.Jump(y);
                sv.Offset = new Vector(x, y);
                return;
            }
            _x.SetTarget(x);
            _y.SetTarget(y);
            if (_x.Settled && _y.Settled)
            {
                sv.Offset = new Vector(x, y);
                return;
            }
            _stopped = false; // a stopped glide whose frame is still to come goes on to the new place
            if (_running) return;
            _running = true;
            Gliding++;
            _last = TimeSpan.MinValue;
            top.RequestAnimationFrame(Frame);
        }

        private void Frame(TimeSpan now)
        {
            var dt = _last == TimeSpan.MinValue ? TimeSpan.FromMilliseconds(16) : now - _last;
            _last = now;
            dt = FrameStep(dt);
            if (_stopped)
            {
                _stopped = _running = false;
                Gliding--;
                return;
            }
            sv.Offset = new Vector(_x.Step(dt), _y.Step(dt));
            if ((_x.Settled && _y.Settled) || TopLevel.GetTopLevel(sv) is not { } top)
            {
                _running = false;
                Gliding--;
                return;
            }
            top.RequestAnimationFrame(Frame);
        }
    }
}

/// <summary>A layout whose children are still moving to their place (HeroRows' shelf): where each one will be, relative to now.</summary>
public interface ISettlingLayout
{
    Avalonia.Vector SettledShift(Avalonia.Visual child);
}

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design;

/// <summary>The ends of a scroller where an item cut by the viewport is hidden instead of half
/// shown.</summary>
[Flags]
public enum CutEdges
{
    None = 0,
    Top = 1,
    Bottom = 2,
    Both = Top | Bottom,
}

/// <summary>
/// A list that scrolls in its own viewport fades out at each end that has more rows past it,
/// over <c>Size.ListEdgeFade</c> (64 px), so a row cut by the viewport reads as "more this way"
/// instead of a line sliced through its text. The fade grows with the distance scrolled (a list at
/// its top has no top
/// fade at all, and the first pixels of a glide do not pop a mask in), and an end with nothing
/// past it stays sharp. Only the mask's alpha counts, so the colours here are not theme colours.
/// A row cut at either end is hidden (<see cref="HideCut"/>): the fade says "more", a sliced line
/// of text never does (release candidate check, 2). A grid of covers (<see cref="AttachGrid"/>)
/// has the same top fade but hides nothing: it stops only on whole rows, so no row is ever cut at
/// rest (release candidate check, 1).
/// </summary>
public static class ScrollEdgeFade
{
    /// <summary>A list (settings, episodes): both ends fade as it scrolls, and a row cut at either
    /// end is hidden.</summary>
    public static void Attach(ScrollViewer sv) => Attach(sv, CutEdges.Both, bottomFade: null);

    /// <summary>
    /// A grid of covers that scrolls by whole rows under its header and ends at the hint bar's band
    /// (PageParts.GridAboveHints): its top fades as a list's does, which shows only while a glide
    /// passes a row under the chips (at rest the top row sits clear, TileRowGap down, and nothing is
    /// cut, so nothing is hidden); its foot always fades over <c>Size.HintBarFade</c>, and the covers
    /// there stay, softened (the row of art coming up is the grid's "more this way").
    /// </summary>
    public static void AttachGrid(ScrollViewer sv) => Attach(sv, CutEdges.None, bottomFade: T.Size.HintBarFade);

    /// <summary>
    /// A list that stops on whole rows and lets the next one run off its foot (a show's episodes):
    /// the row coming up stays, faded, so it is seen rising into place; only a row cut at the top,
    /// under the header, is hidden.
    /// </summary>
    public static void AttachPeek(ScrollViewer sv) => Attach(sv, CutEdges.Top, bottomFade: null);

    /// <summary>
    /// A list on a solid panel: the same look as <see cref="Attach(ScrollViewer)"/>, made by laying the
    /// panel's own colour over the rows at each end instead of masking them. A mask is a layer of its
    /// own, 30 ms a frame where the interface is drawn off screen at 4K (the player's panel). Returns
    /// the list with its ends, to put where the list would go.
    /// </summary>
    public static Panel OnSolid(ScrollViewer sv)
    {
        Border End(string brush, Avalonia.Layout.VerticalAlignment at) => new()
        {
            Height = T.Size.ListEdgeFade, VerticalAlignment = at, IsHitTestVisible = false, Opacity = 0,
            [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(brush),
        };
        var top = End("SolidFadeTop", Avalonia.Layout.VerticalAlignment.Top);
        var bottom = End("SolidFadeBottom", Avalonia.Layout.VerticalAlignment.Bottom);
        void Update()
        {
            HideCut(sv, CutEdges.Both);
            (top.Opacity, bottom.Opacity, _) = Amounts(sv.Offset.Y, sv.Viewport.Height, sv.Extent.Height, sv.Bounds.Height);
        }
        sv.ScrollChanged += (_, _) => Update();
        sv.LayoutUpdated += (_, _) => Update();
        return new Panel { Children = { sv, top, bottom } };
    }

    /// <param name="bottomFade">A foot that always fades over this many pixels (null: it fades as a
    /// list's does).</param>
    private static void Attach(ScrollViewer sv, CutEdges hide, double? bottomFade)
    {
        // Nothing to hide (a grid): no per-item work on every layout pass.
        void Hide() { if (hide != CutEdges.None) HideCut(sv, hide); }
        var top = new GradientStop(Colors.Black, 0);
        var topIn = new GradientStop(Colors.Black, 0);
        var bottomIn = new GradientStop(Colors.Black, 1);
        var bottom = new GradientStop(Colors.Black, 1);
        var mask = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { top, topIn, bottomIn, bottom },
        };
        void Update()
        {
            Hide();
            double height = sv.Bounds.Height;
            var (above, below, share) = Amounts(sv.Offset.Y, sv.Viewport.Height, sv.Extent.Height, height);
            double footShare = share;
            if (bottomFade is { } foot && height > 0)
            {
                below = 1;
                footShare = Math.Min(foot / height, 0.5);
                share = Math.Min(T.Size.ListEdgeFade / height, 0.5);
            }
            if (above <= 0 && below <= 0) { sv.OpacityMask = null; return; }
            topIn.Offset = share;
            bottomIn.Offset = 1 - footShare;
            top.Color = Color.FromArgb((byte)Math.Round(255 * (1 - above)), 0, 0, 0);
            bottom.Color = Color.FromArgb((byte)Math.Round(255 * (1 - below)), 0, 0, 0);
            sv.OpacityMask = mask;
        }
        sv.ScrollChanged += (_, _) => Update();
        // After the content is arranged at its new offset (ScrollChanged can come first).
        sv.LayoutUpdated += (_, _) => Hide();
        // A row that takes focus shows at once, even while the glide is still bringing it in.
        sv.AddHandler(InputElement.GotFocusEvent, (_, _) => Hide(), handledEventsToo: true);
        sv.AddHandler(InputElement.LostFocusEvent, (_, _) => Hide(), handledEventsToo: true);
        sv.SizeChanged += (_, _) => Update();
    }

    /// <summary>Items this rule hid (so it only ever shows again what it hid itself).</summary>
    private static readonly AttachedProperty<bool> HiddenProperty = AvaloniaProperty.RegisterAttached<ScrollViewer, Control, bool>("HiddenByEdge");

    /// <summary>
    /// Hides each item cut by the viewport at the given ends, and shows again each one it hid
    /// that is no longer cut. Items are the children of the list's panel (the scroller's content,
    /// or the panel inside its border). The item that has the focus is never hidden: the cursor
    /// is always seen, even on a row the glide is still bringing into view.
    /// </summary>
    public static void HideCut(ScrollViewer sv, CutEdges edges)
    {
        var panel = sv.Content as Panel ?? (sv.Content as Decorator)?.Child as Panel;
        if (panel is null) return;
        // The scroller arranges its content at minus its offset, so these bounds are already where it
        // is drawn.
        double origin = panel.Bounds.Y;
        if (sv.Content is Decorator d) origin += d.Bounds.Y;
        double viewport = sv.Viewport.Height > 0 ? sv.Viewport.Height : sv.Bounds.Height;
        HideCutIn(panel, origin, viewport, edges);
    }

    private static void HideCutIn(Panel panel, double origin, double viewport, CutEdges edges)
    {
        foreach (var item in panel.Children)
        {
            double top = origin + item.Bounds.Y, bottom = top + item.Bounds.Height;
            bool cut = (edges.HasFlag(CutEdges.Top) && IsCutAt(top, bottom, 0))
                || (edges.HasFlag(CutEdges.Bottom) && viewport > 0 && IsCutAt(top, bottom, viewport));
            // A section of rows (the phone remote's Pair a phone and its phones) that holds the
            // focus stays, but its own rows are judged one by one: a phone under the foot was
            // sliced while the focus sat on Pair a phone.
            // A section is never hidden whole either: one taller than the list (setup's "Show the
            // details", the rehearsal step by step) was cut at all times and so never seen at all.
            bool isSection = item is StackPanel { Orientation: Avalonia.Layout.Orientation.Vertical };
            if (cut && (item.IsKeyboardFocusWithin || isSection)) cut = false;
            if (!cut && item is StackPanel { Orientation: Avalonia.Layout.Orientation.Vertical } section)
                HideCutIn(section, top, viewport, edges);
            if (cut && !item.GetValue(HiddenProperty))
            {
                item.SetValue(HiddenProperty, true);
                item.Opacity = 0;
            }
            else if (!cut && item.GetValue(HiddenProperty))
            {
                item.SetValue(HiddenProperty, false);
                item.Opacity = 1;
            }
        }
    }

    /// <summary>True when an item from <paramref name="top"/> to <paramref name="bottom"/> crosses
    /// the line at <paramref name="edge"/> (half a pixel either way is not a cut).</summary>
    public static bool IsCutAt(double top, double bottom, double edge) => top < edge - 0.5 && bottom > edge + 0.5;

    /// <summary>
    /// How strong each end's fade is (0 none, 1 full: the edge itself is clear) and how much of
    /// the height one fade takes. Full once the list has scrolled a whole fade length from that end.
    /// </summary>
    public static (double Above, double Below, double Share) Amounts(double offset, double viewport, double extent, double height)
    {
        if (height <= 0 || extent <= viewport + 0.5) return (0, 0, 0);
        double fade = T.Size.ListEdgeFade;
        double above = Math.Clamp(offset / fade, 0, 1);
        double below = Math.Clamp((extent - viewport - offset) / fade, 0, 1);
        return (above, below, Math.Min(fade / height, 0.5));
    }
}

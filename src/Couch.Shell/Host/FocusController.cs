using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Couch.Shell.Input;

namespace Couch.Shell.Host;

/// <summary>
/// A page whose first focus is not simply its top-left control (settings starts on the group
/// it shows, not on the header's buttons). Asked only when nothing is remembered for the page.
/// </summary>
public interface IInitialFocus
{
    InputElement? InitialFocus { get; }
}

/// <summary>
/// A page whose start can be on show for something further down (Home's buttons, for a cover on a lower
/// shelf): B there goes back to the top first, though the cursor stands where the page starts.
/// </summary>
public interface IGoesToTop
{
    bool BelowTop { get; }
    void ToTop();
}

/// <summary>
/// Connects the pure FocusNavigator to Avalonia: finds the focusable controls on a page,
/// measures them, and moves Avalonia's keyboard focus. Focus is always set with
/// NavigationMethod.Directional, so Avalonia puts the :focus-visible pseudo-class on the
/// focused control. That pseudo-class is the focus look's only hook: the design system styles
/// it (the "lifted" tvOS look: scale up with a shadow); the host draws no focus of its own and
/// turns off the default focus rings (see FocusVisual).
///
/// How boxes are measured matters (it was the "down does not move" bug): every box is the
/// control's layout rectangle, in design pixels, with no render transforms. The focus lift
/// (scale 1.08 about the centre), the stick tilt and their springs therefore never move a box,
/// so a focused row no longer looks "to the left of" the rows under it, and the TV's Viewbox
/// scale cannot mix scaled positions with unscaled sizes. The search also goes by scroller,
/// innermost first: inside a row or grid, in that scroller's own content (tiles scrolled out
/// of view included, so focus can move on and the scroller follows), then out to the next
/// scroller and finally the page, where anything inside another scroller counts only for the
/// part of it that is on screen. So content scrolled under a header or the top shelf never
/// wins over the next row, and focus never lands on something hidden.
/// </summary>
public static class FocusController
{
    /// <summary>The last control focused in each horizontal row, so coming back to a row returns to it (tvOS).</summary>
    private static readonly ConditionalWeakTable<ScrollViewer, WeakReference<InputElement>> RowMemory = new();

    /// <summary>The control a run of up/down moves started from: its column is the anchor.</summary>
    private static WeakReference<InputElement>? _columnFrom;
    private static bool _lastWasVertical;

    static FocusController()
    {
        InputElement.GotFocusEvent.AddClassHandler<InputElement>((e, args) => { if (ReferenceEquals(args.Source, e)) Remember(e); }, handledEventsToo: true);
    }

    /// <summary>The controls focus can move between on this page.</summary>
    public static List<InputElement> Candidates(Visual page)
    {
        var found = new List<InputElement>();
        if (page.IsEffectivelyVisible) AddCandidates(page, found);
        return found;
    }

    /// <summary>
    /// In the order GetVisualDescendants gives. Every press walks the page, thousands of visuals on
    /// Home, so nothing is made per visual (the nested enumerators were the most allocated thing
    /// while the stick was held), and what is hidden is not looked into.
    /// </summary>
    private static void AddCandidates(Visual parent, List<InputElement> found)
    {
        if (parent.GetVisualChildren() is IReadOnlyList<Visual> list)
            for (int i = 0; i < list.Count; i++) Look(list[i]);
        else
            foreach (var child in parent.GetVisualChildren()) Look(child);

        void Look(Visual child)
        {
            if (!child.IsVisible) return;
            if (child is InputElement e && IsCandidate(e)) found.Add(e);
            AddCandidates(child, found);
        }
    }

    private static bool IsCandidate(InputElement e) =>
        e.Focusable && e.IsEffectivelyVisible && e.IsEffectivelyEnabled
        && KeyboardNavigation.GetIsTabStop(e) && e.Bounds.Width > 0 && e.Bounds.Height > 0;

    /// <summary>
    /// The control's layout box relative to an ancestor, in that ancestor's units, ignoring render
    /// transforms, and as it will be once every motion has settled: a scroller counts at its
    /// glide's target offset (FocusScroller.TargetOffset) and a layout that is still moving says
    /// where its children are going (ISettlingLayout: HeroRows' shelf). So where focus goes next
    /// never depends on how far a glide had got when the button was pressed. Null if it is not inside.
    /// </summary>
    public static FocusRect? LayoutBox(Visual e, Visual ancestor)
    {
        double x = 0, y = 0, height = e.Bounds.Height;
        // A child of a settling layout keeps its bottom edge (HeroRows' rows run to the screen's
        // foot): it moves by the shift and loses that much height.
        if (e.GetVisualParent() is ISettlingLayout own) height -= own.SettledShift(e).Y;
        Visual? v = e;
        while (v is not null && !ReferenceEquals(v, ancestor))
        {
            x += v.Bounds.X;
            y += v.Bounds.Y;
            var parent = v.GetVisualParent();
            if (v is ScrollViewer sv && !ReferenceEquals(v, e))
            {
                // Its content is arranged at minus the current offset; it will be at minus the target.
                var target = FocusScroller.TargetOffset(sv);
                x += sv.Offset.X - target.X;
                y += sv.Offset.Y - target.Y;
            }
            if (parent is ISettlingLayout settling)
            {
                var shift = settling.SettledShift(v);
                x += shift.X;
                y += shift.Y;
            }
            v = parent;
        }
        return v is null ? null : new FocusRect(x, y, e.Bounds.Width, Math.Max(0, height));
    }

    /// <summary>The control's box on the page, cut to the part that is on screen (inside every scroller around it).</summary>
    public static FocusRect? BoxOf(InputElement e, Visual page) => VisibleBox(e, page);

    /// <summary>The box relative to <paramref name="root"/>, cut by every scroller between them.</summary>
    private static FocusRect? VisibleBox(Visual e, Visual root)
    {
        if (LayoutBox(e, root) is not { } box) return null;
        foreach (var sv in e.GetVisualAncestors().TakeWhile(a => !ReferenceEquals(a, root)).OfType<ScrollViewer>())
        {
            if (LayoutBox(sv, root) is not { } port) continue;
            box = box.Intersect(port);
            if (box.IsEmpty) return box;
        }
        return box;
    }

    public static InputElement? Focused(Visual page)
    {
        var focused = TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement() as InputElement;
        return focused is Visual v && (ReferenceEquals(v, page) || page.IsVisualAncestorOf(v)) ? focused : null;
    }

    /// <summary>
    /// One step in a direction. With nothing focused yet, focus lands on the page's first
    /// control instead (so a press is never lost). False at an edge (the caller bumps).
    /// </summary>
    public static bool Move(Visual page, NavAction direction)
    {
        var all = Candidates(page);
        var current = Focused(page);
        if (current is null || !all.Contains(current))
        {
            FocusInitial(page, null);
            return Focused(page) is not null;
        }
        if (Target(page, current, direction, all, out bool remembered) is not { } target) return false;
        bool vertical = direction is NavAction.Up or NavAction.Down;
        if (!vertical || !_lastWasVertical || _columnFrom is null || !_columnFrom.TryGetTarget(out _))
            _columnFrom = new WeakReference<InputElement>(current);
        // Back in a row on the tile it remembered: that tile's column is the anchor from now on.
        if (remembered) _columnFrom = new WeakReference<InputElement>(target);
        if (!target.Focus(NavigationMethod.Directional)) return false;
        _lastWasVertical = vertical;
        return true;
    }

    /// <summary>Where one step would go (null at an edge). Reads the layout only.</summary>
    public static InputElement? Target(Visual page, InputElement current, NavAction direction, IReadOnlyList<InputElement>? candidates = null) =>
        Target(page, current, direction, candidates, out _);

    private static InputElement? Target(Visual page, InputElement current, NavAction direction, IReadOnlyList<InputElement>? candidates, out bool fromMemory)
    {
        fromMemory = false;
        var all = candidates ?? Candidates(page);
        bool vertical = direction is NavAction.Up or NavAction.Down;
        InputElement? anchorFrom = vertical && _lastWasVertical && _columnFrom is not null && _columnFrom.TryGetTarget(out var a) ? a : null;
        bool innermost = true, besideGrid = false;
        foreach (var scope in Scopes(current, page))
        {
            Visual root = scope is ScrollViewer sv && sv.Content is Visual content ? content : scope;
            if (VisibleBox(current, root) is not { } from) { innermost = false; continue; }
            var boxes = new List<FocusRect>();
            var elements = new List<InputElement>();
            foreach (var e in all)
            {
                if (ReferenceEquals(e, current) || !root.IsVisualAncestorOf(e)) continue;
                if (VisibleBox(e, root) is { IsEmpty: false } box) { boxes.Add(box); elements.Add(e); }
            }
            double? anchor = null;
            if (anchorFrom is not null && LayoutBox(anchorFrom, root) is { } col) anchor = vertical ? col.CenterX : col.CenterY;
            int index = FocusNavigator.Next(from, direction, boxes, anchor, sideways: innermost && scope is ScrollViewer, inGrid: besideGrid || (innermost && scope is ScrollViewer));
            innermost = false;
            // Left or Right at either end of a row of tiles is the row's edge (a bump), never a
            // jump into another row: rows scrolled to their ends leave other rows' tiles beside them.
            if (index < 0 && !vertical && scope is ScrollViewer ownRow && ReferenceEquals(ownRow, RowOf(current))) return null;
            // The same at the side of a grid (Games' cover grid): Right from the last tile of a short
            // last row used to escape up to a filter chip, with the grid still scrolled past its first
            // row, and from that chip Down found nothing (overnight sweep, 2026-12-14). Something
            // level with it beside the grid still counts (the beam); only the diagonal jump is gone.
            // Right only: Left from a page's content back to a list on its left (Settings) may be
            // diagonal on purpose.
            if (index < 0 && direction == NavAction.Right && scope is ScrollViewer grid
                && grid.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled && IsGrid(from, boxes)) besideGrid = true;
            if (index < 0) continue;
            var target = elements[index];
            // Coming back to a row by up or down returns to the tile last focused there (tvOS).
            if (vertical && RowOf(target) is { } row && RowOf(current) != row
                && RowMemory.TryGetValue(row, out var memory) && memory.TryGetTarget(out var remembered)
                && !ReferenceEquals(remembered, target) && all.Contains(remembered) && row.IsVisualAncestorOf(remembered))
            {
                fromMemory = true;
                return remembered;
            }
            return target;
        }
        return null;
    }

    /// <summary>
    /// Boxes laid out in more than one column and more than one row (a grid of covers), not a
    /// single list down the side (Settings' groups, whose Right goes on to the rows beside it).
    /// </summary>
    public static bool IsGrid(FocusRect from, IReadOnlyList<FocusRect> others)
    {
        bool sideBySide = false, stacked = false;
        foreach (var b in others.Append(from))
        {
            foreach (var c in others)
            {
                if (b == c) continue;
                bool level = Math.Min(b.Bottom, c.Bottom) - Math.Max(b.Top, c.Top) > Math.Min(b.Height, c.Height) / 2;
                bool inColumn = Math.Min(b.Right, c.Right) - Math.Max(b.Left, c.Left) > Math.Min(b.Width, c.Width) / 2;
                if (level && !inColumn) sideBySide = true;
                if (inColumn && !level) stacked = true;
                if (sideBySide && stacked) return true;
            }
        }
        return false;
    }

    /// <summary>The scrollers around the control, innermost first, then the page itself.</summary>
    private static IEnumerable<Visual> Scopes(Visual current, Visual page)
    {
        foreach (var a in current.GetVisualAncestors())
        {
            if (ReferenceEquals(a, page)) break;
            if (a is ScrollViewer sv) yield return sv;
        }
        yield return page;
    }

    /// <summary>The horizontal-only scroller (a row) the control is in, if any.</summary>
    private static ScrollViewer? RowOf(Visual e) =>
        e.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault() is { } sv
        && sv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled
        && sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled ? sv : null;

    private static void Remember(InputElement e)
    {
        if (RowOf(e) is { } row) RowMemory.AddOrUpdate(row, new WeakReference<InputElement>(e));
    }

    /// <summary>
    /// LT/RT: about a screen's worth in that direction inside the list or grid around focus
    /// (80 % of its viewport), or the last control before the edge. False when nothing lies that way.
    /// </summary>
    public static bool Page(Visual page, NavAction direction)
    {
        var all = Candidates(page);
        var current = Focused(page);
        if (current is null || !all.Contains(current)) { FocusInitial(page, null); return Focused(page) is not null; }
        var sv = current.GetVisualAncestors().TakeWhile(a => !ReferenceEquals(a, page)).OfType<ScrollViewer>()
            .FirstOrDefault(s => s.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled);
        Visual root = sv?.Content as Visual ?? page;
        double distance = sv is { Viewport.Height: > 0 } ? sv.Viewport.Height * 0.8 : 600;
        if (VisibleBox(current, root) is not { } from) return false;
        var boxes = new List<FocusRect>();
        var elements = new List<InputElement>();
        foreach (var e in all)
        {
            if (ReferenceEquals(e, current) || !root.IsVisualAncestorOf(e)) continue;
            if (VisibleBox(e, root) is { IsEmpty: false } box) { boxes.Add(box); elements.Add(e); }
        }
        var vertical = direction == NavAction.PageUp ? NavAction.Up : NavAction.Down;
        int index = FocusNavigator.Page(from, vertical, boxes, distance);
        _lastWasVertical = false;
        return index >= 0 && elements[index].Focus(NavigationMethod.Directional);
    }

    /// <summary>Right stick: scrolls the long text around focus (or the page's first scroller) without moving focus.</summary>
    public static bool Scroll(Visual page, NavAction direction, double step)
    {
        var current = Focused(page);
        var scrollers = (current is not null
                ? current.GetVisualAncestors().TakeWhile(a => !ReferenceEquals(a, page)).OfType<ScrollViewer>()
                : Enumerable.Empty<ScrollViewer>())
            .Concat(page.GetVisualDescendants().OfType<ScrollViewer>())
            .Where(s => s.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled && s.Extent.Height > s.Viewport.Height + 1);
        if (scrollers.FirstOrDefault() is not { } sv) return false;
        double y = Math.Clamp(sv.Offset.Y + (direction == NavAction.ScrollDown ? step : -step), 0, sv.Extent.Height - sv.Viewport.Height);
        if (Math.Abs(y - sv.Offset.Y) < 0.5) return false;
        sv.Offset = new Vector(sv.Offset.X, y);
        return true;
    }

    /// <summary>
    /// Where a page starts, scrolled or not: its own first choice (IInitialFocus), else the first
    /// control by layout (top row, leftmost), wherever the page is scrolled to now.
    /// </summary>
    public static InputElement? StartOf(Visual page) => StartOf(page, cached: false);

    /// <summary>
    /// <paramref name="cached"/>: the hint bar asks on every focus move, and a big page has
    /// thousands of controls to measure (the 2,000-game grid), so the answer is kept per page and
    /// trusted only while that control is still on the page, still usable and still exactly where
    /// it was (one box measured); a rebuild that replaced or moved it finds the start again.
    /// B itself always measures afresh.
    /// </summary>
    private static InputElement? StartOf(Visual page, bool cached)
    {
        if (page is IInitialFocus { InitialFocus: { } first } && first.IsEffectivelyVisible && first.IsEffectivelyEnabled && page.IsVisualAncestorOf(first))
            return first;
        if (cached && StartCache.TryGetValue(page, out var kept) && kept.Element is Visual kv && page.IsVisualAncestorOf(kv)
            && kept.Element.IsEffectivelyVisible && kept.Element.IsEffectivelyEnabled && LayoutBox(kv, page) is { } now && now.Equals(kept.Box))
            return kept.Element;
        var candidates = Candidates(page);
        var boxes = candidates.Select(c => LayoutBox((Visual)c, page) ?? default).ToList();
        int index = FocusNavigator.First(boxes);
        if (index < 0) { StartCache.Remove(page); return null; }
        StartCache.AddOrUpdate(page, new StartEntry(candidates[index], boxes[index]));
        return candidates[index];
    }

    private sealed record StartEntry(InputElement Element, FocusRect Box);

    private static readonly ConditionalWeakTable<Visual, StartEntry> StartCache = new();

    /// <summary>Focus is somewhere other than where the page starts (B would go back there first).</summary>
    public static bool AwayFromStart(Visual page) => page is IGoesToTop { BelowTop: true } || Focused(page) is { } now && StartOf(page, cached: true) is { } start && !ReferenceEquals(now, start);

    /// <summary>
    /// B deep in a page (tvOS): focus goes back to where the page starts (<see cref="StartOf"/>), the
    /// scrollers glide with it, and rows scrolled sideways start at their first tile again. False
    /// when focus is already there.
    /// </summary>
    public static bool BackToStart(Visual page)
    {
        var before = Focused(page);
        if (before is null || StartOf(page) is not { } start) return false;
        var below = page is IGoesToTop { BelowTop: true } top ? top : null;
        if (ReferenceEquals(start, before))
        {
            if (below is null) return false;
            Design.Controls.CouchSounds.Player.Play(Couch.Core.Design.UiSound.Move); // the cursor stays, the page goes
        }
        _lastWasVertical = false;
        below?.ToTop();
        if (!ReferenceEquals(start, before) && !start.Focus(NavigationMethod.Directional)) return false;
        foreach (var sv in page.GetVisualDescendants().OfType<ScrollViewer>())
            if (sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled && sv.Offset.X > 0 && !sv.IsVisualAncestorOf((Visual)start))
                sv.Offset = new Vector(0, sv.Offset.Y);
        return true;
    }

    /// <summary>Focus for a page just shown: what was focused there before, else the page's own choice, else the first control on screen.</summary>
    /// <param name="tag">What the remembered control was, when the control itself is no longer kept.</param>
    public static void FocusInitial(Visual page, object? remembered, object? tag = null)
    {
        _lastWasVertical = false;
        if (remembered is InputElement e && IsCandidate(e) && page.IsVisualAncestorOf(e)
            && e.Focus(NavigationMethod.Directional)) return;
        // Made again while the page was covered: the new control for the same thing.
        if ((remembered as Control)?.Tag is { } was) tag = was;
        if (tag is not null && Candidates(page).FirstOrDefault(c => c is Control { Tag: { } t } && t.Equals(tag)) is { } again
            && again.Focus(NavigationMethod.Directional)) return;
        if (page is IInitialFocus { InitialFocus: { } first } && first.IsEffectivelyVisible && first.IsEffectivelyEnabled
            && page.IsVisualAncestorOf(first) && first.Focus(NavigationMethod.Directional)) return;
        var candidates = Candidates(page);
        var boxes = candidates.Select(c => VisibleBox(c, page) ?? default).ToList();
        // On screen first: a control scrolled out of view is not the obvious place to start.
        var visible = Enumerable.Range(0, boxes.Count).Where(i => !boxes[i].IsEmpty).ToList();
        int index = visible.Count > 0 ? visible[FocusNavigator.First(visible.Select(i => boxes[i]).ToList())] : FocusNavigator.First(boxes);
        if (index >= 0) candidates[index].Focus(NavigationMethod.Directional);
    }

    /// <summary>Presses the focused control the way UI Automation would (Button: Click and Command; toggles: toggle).</summary>
    public static bool Activate(Visual page)
    {
        if (Focused(page) is not Control c) return false;
        Design.Controls.FocusFeedback.Press(c);
        var peer = ControlAutomationPeer.CreatePeerForElement(c);
        switch (peer)
        {
            case IInvokeProvider invoke: invoke.Invoke(); return true;
            case IToggleProvider toggle: toggle.Toggle(); return true;
            default: return false;
        }
    }
}

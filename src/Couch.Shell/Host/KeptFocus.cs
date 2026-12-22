using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;

namespace Couch.Shell.Host;

/// <summary>
/// A page that made its controls again while it was covered knows better than the frame where the
/// cursor goes. Without this, B from a film's page whose list had changed meanwhile (the film
/// watched, a Plex server read again) found none of the new covers laid out yet and put the cursor on
/// the page's first control: on Watch's line that is Up next, and Watch went there.
/// </summary>
public interface IKeepsPlace
{
    /// <summary>The cursor back where it was, or beside it when that is gone. False: nothing was made again.</summary>
    bool TakeFocusBack();
}

/// <summary>
/// Where the cursor is on a page about to make (some of) its controls again. A control taken off
/// the page loses the focus and nothing gets it, so the next press started at the top of the page.
/// Taken before (<see cref="Of"/>), given back after (<see cref="Back"/>): the control with the same
/// Tag, else, when that one is gone, the one that came after it in its row, then the one before.
/// </summary>
public sealed class KeptFocus
{
    private readonly object _tag;
    private readonly List<(object Tag, Visual? Row)> _order;

    private KeptFocus(Visual page, object tag)
    {
        _tag = tag;
        _order = [.. FocusController.Candidates(page).OfType<Control>().Where(c => c.Tag is not null).Select(c => (c.Tag!, c.GetVisualParent()))];
    }

    /// <summary>The focused control's place, or null when nothing on the page with a Tag has the focus.</summary>
    public static KeptFocus? Of(Visual page) => FocusController.Focused(page) is Control { Tag: { } tag } ? new KeptFocus(page, tag) : null;

    /// <summary>The place of the control with this tag, focused or not (the page may be behind another one).</summary>
    public static KeptFocus? At(Visual page, object? tag) => tag is null ? null : new KeptFocus(page, tag);

    /// <summary>The focus back. False when neither it nor any neighbour is there.</summary>
    public bool Back(Visual page)
    {
        var now = new Dictionary<object, Control>();
        foreach (var c in FocusController.Candidates(page)) if (c is Control { Tag: { } tag } control) now.TryAdd(tag, control);
        if (now.TryGetValue(_tag, out var same)) return same.Focus(NavigationMethod.Directional);
        int at = _order.FindIndex(o => o.Tag.Equals(_tag));
        if (at < 0) return false;
        bool Try(int i, bool sameRow) => i >= 0 && i < _order.Count && (!sameRow || ReferenceEquals(_order[i].Row, _order[at].Row))
            && now.TryGetValue(_order[i].Tag, out var c) && c.Focus(NavigationMethod.Directional);
        foreach (bool sameRow in new[] { true, false })
            for (int d = 1; d < _order.Count; d++)
                if (Try(at + d, sameRow) || Try(at - d, sameRow)) return true;
        return false;
    }

    /// <summary>
    /// The focus back at once, the new controls laid out for it: left for later, the frame's own rule
    /// after a press (something always has the focus) had put it at the page's start. Later when they
    /// cannot take it yet, unless the cursor went somewhere else meanwhile.
    /// </summary>
    public void BackSoon(Control page) => WhenInFront(page, () =>
    {
        page.UpdateLayout();
        if (Back(page)) return;
        Dispatcher.UIThread.Post(() => WhenInFront(page, () =>
        {
            if (FocusController.Focused(page) is null) Back(page);
        }), DispatcherPriority.Loaded);
    });

    /// <summary>
    /// Moves the page's focus now, or, with a menu or dialog over the page, once that has closed: focus
    /// taken behind an open menu left the menu without its cursor. Never for a page no longer in front.
    /// </summary>
    public static void WhenInFront(Control page, Action move)
    {
        if (Sheets.FrameOf(page) is not { HasOverlay: true } frame) { move(); return; }
        frame.Changed += Look;
        void Look()
        {
            if (frame.HasOverlay) return;
            frame.Changed -= Look;
            if (frame.CurrentPage is not Visual front || !(ReferenceEquals(front, page) || front.IsVisualAncestorOf(page))) return;
            bool outer = CouchSounds.Quiet;
            CouchSounds.Quiet = true; // the closing has sounded
            try { move(); }
            finally { CouchSounds.Quiet = outer; }
        }
    }
}

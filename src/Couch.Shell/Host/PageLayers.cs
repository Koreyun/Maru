using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Couch.Shell.Host;

/// <summary>
/// A page that stays built and in the window, only hidden, while a page opened from it is on top,
/// so B shows it again at once. Taking a page of tiles out of the window and putting it back styles
/// every tile again: 70 ms for Watch, over a second for a grid of 781 films (2026-12-15).
/// It is not detached and attached then, so it is told instead.
/// </summary>
public interface IStaysUnder
{
    /// <summary>Another page is on top: stop what only matters on screen (previews, following changes).</summary>
    void Covered();

    /// <summary>About to show again, before it is drawn: catch up with what changed meanwhile.</summary>
    void ShownAgain();
}

/// <summary>
/// The pages in the window: the one on show, the one leaving while the change runs, and the
/// <see cref="IStaysUnder"/> pages below it in the stack, hidden. A hidden page is neither laid
/// out nor drawn. Each page has its own slot, so the change fades the slot, never the page itself.
/// </summary>
public sealed class PageLayers : Panel
{
    private readonly Dictionary<Control, Panel> _slots = [];
    private CancellationTokenSource? _change;
    private Control? _leaving;
    private bool _keepLeaving;
    // Pages in the window that are in no stack: made before anyone opened them, or left untouched (ReadyTabs).
    private readonly HashSet<Control> _aside = [];
    private Border? _sheet;

    /// <summary>The slot of the page this control is on; null for what is on no page (a panel, the quick menu, a gallery sheet).</summary>
    public static Panel? SlotOf(Visual part)
    {
        for (var v = part; v.GetVisualParent() is { } parent; v = parent)
            if (parent is PageLayers) return v as Panel;
        return null;
    }

    /// <summary>
    /// The part is on a page nobody can see: made ahead or kept, and not on its way out. What changes
    /// there lands at once. A fade behind the sheet kept the window drawing for half a second after the
    /// page was made ready, and the next press waited for its frames (ReadyPage, 2026-12-22).
    /// </summary>
    public static bool Unseen(Visual part) =>
        SlotOf(part) is { } slot && slot.GetVisualParent() is PageLayers layers && slot.Children is [var page, ..]
        && layers._aside.Contains(page) && !ReferenceEquals(page, layers._leaving);

    /// <summary>
    /// Tells a moving part of a page (a hero pushing in, a busy ring) when its page can be seen: an
    /// animation on a hidden page draws nothing and still makes the window draw every frame.
    /// </summary>
    public static void WhileSeen(Control part, Action<bool> changed)
    {
        Panel? slot = null;
        void Look(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty) changed(slot!.IsVisible);
        }
        part.AttachedToVisualTree += (_, _) =>
        {
            slot = SlotOf(part);
            if (slot is not null) slot.PropertyChanged += Look;
            changed(slot?.IsVisible != false);
        };
        part.DetachedFromVisualTree += (_, _) =>
        {
            if (slot is not null) slot.PropertyChanged -= Look;
            slot = null;
            changed(false);
        };
    }

    /// <summary>The page change animation; null swaps at once.</summary>
    public IPageTransition? PageTransition { get; set; }

    /// <summary>The page on show.</summary>
    public Control? Shown { get; private set; }

    /// <summary>The pages in the window, hidden ones included (tests).</summary>
    public IReadOnlyCollection<Control> Held => _slots.Keys;

    /// <summary>Asked about a page leaving the stack: keep it as it is, hidden, to be shown again (ReadyTabs).</summary>
    public Func<Control, bool>? KeepAside { get; set; }

    /// <summary>The page, or the page this control is on, is kept outside the stack (ReadyTabs).</summary>
    public bool IsAside(Visual part) => _aside.Count > 0 && _aside.Any(p => ReferenceEquals(p, part) || p.IsVisualAncestorOf(part));

    /// <summary>
    /// Puts a page nobody has opened yet in the window, asleep, in the slot it will be shown in: styled,
    /// laid out and drawn once under everything, behind a sheet of the window's own colour, so nobody
    /// sees it. <see cref="HideAside"/> ends that; <see cref="Show"/> then only has to uncover it.
    /// </summary>
    public void PutAside(Control page)
    {
        if (_slots.ContainsKey(page)) return;
        (page as IStaysUnder)?.Covered();
        if (_sheet is null)
        {
            _sheet = new Border { ZIndex = -1, IsHitTestVisible = false, IsVisible = false };
            _sheet[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BgBase");
            Children.Add(_sheet);
        }
        _sheet.IsVisible = true;
        _aside.Add(page);
        Children.Add(_slots[page] = new Panel { Children = { page }, ZIndex = -2, IsHitTestVisible = false });
    }

    /// <summary>The page has been drawn: hidden until it is shown.</summary>
    public void HideAside(Control page)
    {
        if (_aside.Contains(page)) _slots[page].IsVisible = false;
        if (_sheet is not null) _sheet.IsVisible = _aside.Any(p => _slots[p].IsVisible);
    }

    /// <summary>The page is not wanted any more.</summary>
    public void DropAside(Control page)
    {
        if (!_aside.Remove(page)) return;
        if (ReferenceEquals(page, _leaving)) _keepLeaving = false; // goes when the change has ended
        else Remove(page);
        if (_sheet is not null) _sheet.IsVisible = _aside.Any(p => _slots[p].IsVisible);
    }

    /// <summary>Shows <paramref name="page"/>; <paramref name="stack"/> is every page still open, for which ones to keep.</summary>
    public void Show(Control page, bool forward, IReadOnlyList<Control> stack)
    {
        // A change still running ends here: what was leaving has left (its page may be the next one shown).
        _change?.Cancel();
        _change = null;
        FinishLeaving();
        if (ReferenceEquals(page, Shown)) return;

        var old = Shown;
        Shown = page;
        // Pages closed from under the top one, or by a tab switch, need no place any more.
        foreach (var gone in _slots.Keys.Where(p => p != old && p != page && !stack.Contains(p) && !_aside.Contains(p)).ToList()) Remove(gone);

        if (_slots.TryGetValue(page, out var slot)) (page as IStaysUnder)?.ShownAgain();
        else
        {
            _slots[page] = slot = new Panel { Children = { page } };
            Children.Add(slot);
        }
        if (_aside.Remove(page))
        {
            slot.IsHitTestVisible = true;
            if (_sheet is not null) _sheet.IsVisible = _aside.Any(p => _slots[p].IsVisible);
        }
        slot.ZIndex = 0;
        slot.Opacity = 1;
        slot.IsVisible = true;
        if (old is null) return;

        _leaving = old;
        bool open = stack.Contains(old);
        _keepLeaving = old is IStaysUnder && (open || KeepAside?.Invoke(old) == true);
        if (_keepLeaving && !open)
        {
            _aside.Add(old);
            _slots[old].IsHitTestVisible = false;
        }
        if (_keepLeaving) ((IStaysUnder)old).Covered();
        if (PageTransition is not { } transition) { FinishLeaving(); return; }
        _ = Run(transition, _slots[old], slot, forward, (_change = new CancellationTokenSource()).Token);
    }

    private async Task Run(IPageTransition transition, Panel from, Panel to, bool forward, CancellationToken ct)
    {
        await transition.Start(from, to, forward, ct);
        if (!ct.IsCancellationRequested) FinishLeaving();
    }

    private void FinishLeaving()
    {
        if (_leaving is not { } page) return;
        _leaving = null;
        if (_keepLeaving) _slots[page].IsVisible = false;
        else Remove(page);
    }

    private void Remove(Control page)
    {
        if (!_slots.Remove(page, out var slot)) return;
        Children.Remove(slot);
        slot.Children.Clear(); // free to be shown again later
    }
}

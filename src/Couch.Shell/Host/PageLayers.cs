using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Animation;
using Avalonia.Controls;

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

    /// <summary>The page change animation; null swaps at once.</summary>
    public IPageTransition? PageTransition { get; set; }

    /// <summary>The page on show.</summary>
    public Control? Shown { get; private set; }

    /// <summary>The pages in the window, hidden ones included (tests).</summary>
    public IReadOnlyCollection<Control> Held => _slots.Keys;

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
        foreach (var gone in _slots.Keys.Where(p => p != old && p != page && !stack.Contains(p)).ToList()) Remove(gone);

        if (_slots.TryGetValue(page, out var slot)) (page as IStaysUnder)?.ShownAgain();
        else
        {
            _slots[page] = slot = new Panel { Children = { page } };
            Children.Add(slot);
        }
        slot.Opacity = 1;
        slot.IsVisible = true;
        if (old is null) return;

        _leaving = old;
        _keepLeaving = old is IStaysUnder && stack.Contains(old);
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

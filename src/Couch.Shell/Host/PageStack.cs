using System;
using System.Collections.Generic;

namespace Couch.Shell.Host;

/// <summary>
/// The pages the user has walked through, newest on top, with back. Each page remembers what
/// was focused on it, so coming back puts the cursor where it was. Pure (no Avalonia), so the
/// rules are tested without a window.
/// </summary>
public sealed class PageStack<TPage> where TPage : class
{
    private readonly List<Entry> _pages = [];

    private sealed class Entry(TPage page)
    {
        public TPage Page { get; } = page;
        public object? Focused { get; set; }
    }

    /// <summary>The page changed: (new page, forward = pushed rather than popped, focus to restore or null).</summary>
    public event Action<TPage, bool, object?>? Changed;

    public TPage? Current => _pages.Count == 0 ? null : _pages[^1].Page;

    public int Count => _pages.Count;

    public bool CanGoBack => _pages.Count > 1;

    /// <summary>Remembers what is focused on the current page (called before leaving it).</summary>
    public void RememberFocus(object? focused)
    {
        if (_pages.Count > 0) _pages[^1].Focused = focused;
    }

    public void Push(TPage page)
    {
        _pages.Add(new Entry(page));
        Changed?.Invoke(page, true, null);
    }

    /// <summary>Puts a page in place of the one on top (switching top tabs), so Back still goes where it went before.</summary>
    public void Replace(TPage page)
    {
        if (_pages.Count == 0) { Push(page); return; }
        _pages[^1] = new Entry(page);
        Changed?.Invoke(page, true, null);
    }

    /// <summary>The pages from the bottom (Home) to the top.</summary>
    public IReadOnlyList<TPage> All => _pages.ConvertAll(e => e.Page);

    /// <summary>Back one page. False on the first page (it stays).</summary>
    public bool Back()
    {
        if (!CanGoBack) return false;
        _pages.RemoveAt(_pages.Count - 1);
        var top = _pages[^1];
        Changed?.Invoke(top.Page, false, top.Focused);
        return true;
    }

    /// <summary>
    /// Drops the pages above the first <paramref name="count"/> without showing any of them (a
    /// tab switch from inside a space: the page that replaces them is shown next).
    /// </summary>
    public void TrimTo(int count)
    {
        count = Math.Max(1, count);
        if (_pages.Count > count) _pages.RemoveRange(count, _pages.Count - count);
    }

    /// <summary>
    /// Takes a page out from under the top one, without showing anything (the top stays). False
    /// when it is not in the stack, is the top page (use <see cref="Back"/>) or is the first page.
    /// </summary>
    public bool RemoveBelowTop(TPage page)
    {
        int i = _pages.FindIndex(e => ReferenceEquals(e.Page, page));
        if (i <= 0 || i == _pages.Count - 1) return false;
        _pages.RemoveAt(i);
        return true;
    }

    /// <summary>Back to the first page, as Guide or Home might do.</summary>
    public bool BackToRoot()
    {
        if (!CanGoBack) return false;
        _pages.RemoveRange(1, _pages.Count - 1);
        var top = _pages[0];
        Changed?.Invoke(top.Page, false, top.Focused);
        return true;
    }
}

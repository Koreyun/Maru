using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Shell.Controls.Keyboard;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Search;

/// <summary>What the search page needs from the shell.</summary>
public sealed class SearchContext
{
    /// <summary>Everything searchable, read when the page opens.</summary>
    public required Func<IEnumerable<SearchItem>> Items { get; init; }

    /// <summary>The index of <see cref="Items"/>, where the caller keeps one while they are unchanged
    /// (SearchRoutes); null: made from Items.</summary>
    public Func<SearchIndex>? Index { get; init; }

    /// <summary>Loads a result's 16:9 art and hands it over on the interface thread.</summary>
    public Action<SearchItem, Action<IImage>> LoadArt { get; init; } = (_, _) => { };

    /// <summary>A result was chosen (a game opens its details page, a film or show the media page).</summary>
    public Action<SearchItem> Open { get; init; } = _ => { };

    public ILogger Log { get; init; } = Serilog.Core.Logger.None;

    /// <summary>Leaves search (Y): back one page. Null where there is nowhere to go (screenshots).</summary>
    public Func<bool>? Back { get; init; }

    /// <summary>Rendering offscreen for screenshots: no focus moves.</summary>
    public bool Capture { get; init; }

    /// <summary>Where the recent searches are kept (the shell's views.json, per Windows user; in
    /// memory otherwise).</summary>
    public Couch.Core.Browse.ViewMemory Recent { get; init; } = Couch.Core.Browse.ViewMemory.InMemory();

    /// <summary>Names worth a search before anything was ever searched (what was played last), at
    /// most a row.</summary>
    public Func<IReadOnlyList<string>> Suggestions { get; init; } = () => [];
}

/// <summary>
/// Search: type with the on-screen keyboard (or a physical keyboard) and the results update
/// with every letter, across games and, when the media library exists, films and shows.
/// Layout on the design canvas, top to bottom: the text field and keyboard, the filter chips,
/// one row of 16:9 result tiles. Down from the keyboard reaches the chips, then the results;
/// Done jumps straight to the first result.
/// </summary>
public sealed class SearchPage : UserControl, INavActionHandler, ITextInputTarget, IButtonHints
{
    private readonly SearchContext _ctx;
    private readonly SearchIndex _index;
    private readonly CouchTextField _field;
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = T.Space.S };
    private readonly StackPanel _tiles = PageParts.TileRow(); // the gap of every row of tiles
    // The results row's title, like every row's (PageParts.RowTitle): what was found, in sentence case.
    private readonly TextBlock _count = PageParts.RowTitle("");
    private readonly List<(FilterChip Chip, CouchChip View)> _chipViews = [];
    // With the field empty: recent searches (or suggestions) as chips, in the results' place.
    private readonly StackPanel _recent = new() { Orientation = Orientation.Horizontal, Spacing = T.Space.S };
    private readonly ScrollViewer _results;
    private readonly ScrollViewer _recentRow;
    // Nothing found: the shared notice, in the results' place, with Clear search.
    private readonly ContentControl _empty = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
    private SearchFilter _filter = SearchFilter.None;

    public SearchPage(SearchContext ctx, string initialQuery = "")
    {
        long opening = System.Diagnostics.Stopwatch.GetTimestamp();
        _ctx = ctx;
        _index = ctx.Index?.Invoke() ?? new SearchIndex(ctx.Items());
        Keyboard = new OnScreenKeyboard(initialQuery, autoCapitalize: false);
        _field = new CouchTextField
        {
            Text = initialQuery,
            Placeholder = "Games, films and shows",
            Icon = ScreenCanvas.Resource<Geometry>("IconSearch"),
        };
        // Results follow every key, live.
        Keyboard.TextChanged += _ => Refresh();
        Keyboard.Edited += () => KeyboardHints.Show(_field, Keyboard, "Games, films and shows");
        Keyboard.Done += _ =>
        {
            if (Results.Count > 0 && Keyboard.Text.Trim().Length > 0) Remember(Keyboard.Text);
            FocusFirstResult();
        };

        foreach (var chip in SearchFilters.For(_index))
        {
            var view = new CouchChip { Content = chip.Label };
            view.Click += (_, _) => { _filter = chip.Press(_filter); Refresh(); };
            _chipViews.Add((chip, view));
            _chips.Children.Add(view);
        }

        // The page is laid out to fit above the hint bar's band, so its gaps are the tight
        // end of the scale.
        var top = new StackPanel
        {
            Spacing = T.Space.M,
            // On the safe margin like the chips and results below it: one left edge on the page.
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { Keyboard },
        };
        var results = _results = new ScrollViewer
        {
            // The row runs to the screen's edges like every row of tiles (home, films and shows): the
            // negative margin reaches the edge, the padding keeps the first tile on the safe edge
            // and leaves room above and below for the focus lift.
            // The scroller clips, and the lifted tile's ring stands further out than that room (cut
            // off at the top and bottom, seen on a TV 2026-12-14): as on every row (HeroRows.RingReach),
            // the scroller reaches out by the difference and the tiles keep their place on screen.
            Content = new Border { Padding = new Thickness(T.SafeArea.Horizontal, T.Space.M + HeroRows.RingReach, T.Size.RowEndRoom, T.Space.M + HeroRows.RingReach), Child = _tiles },
            Margin = new Thickness(-T.SafeArea.Horizontal, -HeroRows.RingReach, -T.SafeArea.Horizontal, -HeroRows.RingReach),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        PageParts.FadeLeadingEdge(results);
        _recentRow = PageParts.ChipRow(_recent, T.Space.Xs);
        _recentRow.IsVisible = false;
        var filters = PageParts.ChipRow(_chips, T.Space.Xs);
        filters.IsVisible = _chipViews.Count > 0;
        var bottom = new StackPanel
        {
            Spacing = T.Space.Xs,
            Children =
            {
                filters,
                _count,
                results,
                _recentRow,
            },
        };
        // Nothing found: the shared notice stands beside the keyboard, where there is room for a
        // whole notice above the hint bar (the results' row below is too short for one); Right
        // from the keyboard reaches its button.
        // The top tabs (LB and RB) on the top line, where Home, Games and Watch have them; the
        // field beside the keyboard, at its top, with the nothing-found notice under it. Above the
        // keyboard there was room for the field or the tabs, not both.
        Tabs = PageParts.TopTabs(Host.ShellRoutes.Search);
        var beside = new StackPanel
        {
            Spacing = T.Space.L,
            Margin = new Thickness(T.Space.Xxl, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Children = { _field, _empty },
        };
        var keys = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { top, beside } };
        Grid.SetColumn(beside, 1);
        // Clear of the sill under the marked tab; bigger text needs the room itself.
        var head = new StackPanel { Spacing = Design.ShellAccessibility.Current.TextScale > 1 ? T.Space.M : T.Space.L, Children = { Tabs, keys } };
        _empty.VerticalAlignment = VerticalAlignment.Top;
        _empty.HorizontalAlignment = HorizontalAlignment.Stretch;
        var layout = new DockPanel
        {
            // Inside the safe area and above the hint bar's band: results never run under the bar.
            Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, T.Size.HintBarReserve),
            LastChildFill = true,
            Children = { head, bottom },
        };
        DockPanel.SetDock(head, Dock.Top);
        // Bigger text makes the results' title taller: the gaps above it close up to make room (Text size).
        bool bigText = Design.ShellAccessibility.Current.TextScale > 1;
        bottom.Margin = new Thickness(0, bigText ? 0 : T.Space.M, 0, 0);
        if (bigText) bottom.Spacing = T.Space.Xxs;
        // The focused tile's ring kept a little clear of the title over the row.
        else results.Margin = new Thickness(-T.SafeArea.Horizontal, T.Space.Xs - HeroRows.RingReach, -T.SafeArea.Horizontal, -HeroRows.RingReach);
        Content = ScreenCanvas.Wrap(layout);

        // Whatever gets focus glides to a comfortable place (Host/FocusScroller).
        FocusScroller.Attach(this);
        Refresh();
        if (!ctx.Capture) Dispatcher.UIThread.Post(() => Keyboard.FocusKey(), DispatcherPriority.Loaded);
        ctx.Log.Information("{Line:l}", $"search: opened with {_index.Count} items, {_chipViews.Count} filters in {System.Diagnostics.Stopwatch.GetElapsedTime(opening).TotalMilliseconds:0.0} ms");
    }

    public OnScreenKeyboard Keyboard { get; }

    /// <summary>The top tabs, beside the keyboard (tests).</summary>
    public CouchTabBar Tabs { get; }

    public IReadOnlyList<SearchResult> Results { get; private set; } = [];

    /// <summary>The words over the results' place now: what was found, recent searches, suggestions
    /// (tests).</summary>
    public string ResultsTitle => _count.Text ?? "";

    /// <summary>The notice in the results' place (nothing found), or null (tests).</summary>
    public CouchNotice? EmptyNotice => _empty.IsVisible ? _empty.Content as CouchNotice : null;

    /// <summary>The recent-search (or suggestion) chips on show, then Clear recent searches
    /// (tests).</summary>
    public IReadOnlyList<CouchChip> RecentChips => _recentRow.IsVisible ? [.. _recent.Children.OfType<CouchChip>()] : [];

    public bool HandleAction(NavAction action)
    {
        // Y is Search on every page; here it has nothing more to do (B leaves, as everywhere).
        // Right from a key on the keyboard's right edge reaches the nothing-found notice beside it
        // (the keyboard's own rows wrap around, so it would never let focus out sideways).
        if (action == NavAction.Right && _empty.IsVisible && OnKeyboardRightEdge()
            && _empty.Content is Control notice && notice.GetVisualDescendants().OfType<CouchButton>().FirstOrDefault() is { } button)
        {
            button.Focus(NavigationMethod.Directional);
            return true;
        }
        return Keyboard.HandleAction(action);
    }

    public IReadOnlyList<ButtonHint>? Hints(InputElement? focused) => KeyboardHints.For(Keyboard);

    public bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.Back: Keyboard.Erase(); return true;
            case Key.Space: Keyboard.Space(); return true; // on this page Space types
            case Key.Enter: return Keyboard.EnterAfterTyping(); // else it presses
            default: return false;
        }
    }

    public void TypeText(string text) => Keyboard.TypeText(text);

    private void Refresh()
    {
        foreach (var (chip, view) in _chipViews)
        {
            view.IsSelected = chip.IsOn(_filter);
            HintText.SetActivate(view, chip.Hint(_filter));
        }
        var all = _index.Search(Keyboard.Text, _filter, int.MaxValue);
        Results = all.Count <= SearchIndex.DefaultMax ? all : [.. all.Take(SearchIndex.DefaultMax)]; // the count says them all
        bool typed = Keyboard.Text.Trim().Length > 0;
        // The field empty: recent searches first, else suggestions, else everything there is. A
        // filter chosen asks for what it allows: its tiles, not the recent searches.
        bool browsing = typed || _filter != SearchFilter.None;
        IReadOnlyList<string> recent = browsing ? [] : _ctx.Recent.RecentSearches();
        IReadOnlyList<string> suggestions = browsing || recent.Count > 0 ? [] : [.. _ctx.Suggestions().Take(Couch.Core.Browse.ViewMemory.MaxRecentSearches)];
        ShowRecent(recent, suggestions);
        // Only a row that will be seen is made: with the recent searches in its place, sixty tiles
        // were built and laid out unseen each time the field emptied.
        if (_recentRow.IsVisible) ForgetNextRow();
        else ShowResults(Results);
        var empty = Results.Count > 0 || _recentRow.IsVisible ? null
            : _filter != SearchFilter.None && _index.Search(Keyboard.Text, null, max: 1).Count > 0 ? States.NothingWithTheseFilters
            : typed ? States.NoSearchResults(Keyboard.Text) : States.NothingToSearch;
        if (empty is not null)
        {
            var notice = EmptyStateView.Build(empty, OnEmptyAction);
            // The room beside the keyboard, not the dialog width.
            notice.Width = double.NaN;
            notice.HorizontalAlignment = HorizontalAlignment.Stretch;
            notice.VerticalAlignment = VerticalAlignment.Top;
            // No medallion: the notice stays within the keyboard's height, so the chips below
            // never move as the results run out (the medallion made it taller at every text size).
            notice.Classes.Add("compact");
            _empty.Content = notice;
        }
        else _empty.Content = null;
        _empty.IsVisible = empty is not null;
        // The notice stands in the field's place: its title says what was typed ("Nothing found
        // for …"), and under the tabs there is no height for both at bigger text sizes.
        _field.IsVisible = empty is null;
        _results.IsVisible = empty is null && !_recentRow.IsVisible;
        _count.IsVisible = empty is null; // the notice says it in its own title
        _count.Text = all.Count switch
        {
            _ when recent.Count > 0 => "Recent searches",
            _ when suggestions.Count > 0 => "Suggestions",
            0 when typed => $"Nothing found for “{Keyboard.Text.Trim()}”",
            0 => "Nothing to search yet",
            1 => "1 result",
            int n when typed || _filter != SearchFilter.None => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{n:N0} results"),
            int n => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Everything · {n:N0}"),
        };
    }

    // Every result's tile, kept while the page is open: going back and forth between filters (the
    // genre chips) or letters shows the same tiles again, art and all, instead of new ones that
    // start as coloured placeholders with the title written on them and then change to the art.
    private readonly Dictionary<string, CouchTile> _tileFor = new(StringComparer.Ordinal);
    // The row waiting to replace the one on show until its first tiles' art is in (ArtWaitMs).
    private List<CouchTile>? _nextRow;
    private int _rowGeneration;

    /// <summary>
    /// How long a new row of results waits for the art of the tiles on screen before it shows
    /// anyway (a picture that has to be read from disk). Art already decoded shows at once.
    /// </summary>
    public const int ArtWaitMs = 150;

    /// <summary>How many tiles from the start of the row count as on screen for <see cref="ArtWaitMs"/>.</summary>
    private const int TilesOnScreen = 8;

    private void ShowResults(IReadOnlyList<SearchResult> results)
    {
        int generation = ++_rowGeneration;
        var row = new List<CouchTile>(results.Count);
        int waiting = 0;
        bool built = false; // art handed over while the row is still being made counts, and shows nothing yet
        for (int i = 0; i < results.Count; i++)
        {
            var item = results[i].Item;
            if (_tileFor.TryGetValue(item.Id, out var kept)) { row.Add(kept); continue; }
            var tile = new CouchTile { Title = item.Title, Subtitle = item.Subtitle, Tag = item.Id };
            tile.Classes.Add("wide");
            HintText.SetActivate(tile, "Details"); // a game, film or show opens its page, as on every tile
            tile.Click += (_, _) =>
            {
                if (Keyboard.Text.Trim().Length > 0) Remember(Keyboard.Text);
                _ctx.Open(item);
            };
            _tileFor[item.Id] = tile;
            row.Add(tile);
            bool counts = i < TilesOnScreen && !string.IsNullOrEmpty(item.Art) && !_ctx.Capture;
            bool arrived = false;
            if (counts) waiting++;
            _ctx.LoadArt(item, img =>
            {
                tile.Source = img;
                if (!counts || arrived) return;
                arrived = true;
                // The last picture the waiting row needed: it shows now.
                if (--waiting == 0 && built && generation == _rowGeneration) ShowNextRow();
            });
        }
        _nextRow = row;
        built = true;
        if (waiting == 0) ShowNextRow();
        else Dispatcher.UIThread.Post(async () =>
        {
            await System.Threading.Tasks.Task.Delay(ArtWaitMs);
            if (generation == _rowGeneration) ShowNextRow();
        });
    }

    /// <summary>The row of results made last goes on show, if it is not already.</summary>
    private void ShowNextRow()
    {
        if (_nextRow is not { } row) return;
        _nextRow = null;
        if (_tiles.Children.Count == row.Count && _tiles.Children.Zip(row).All(p => ReferenceEquals(p.First, p.Second))) return;
        FocusScroller.ToStart(_results); // new results start at the best match, wherever the last row was left
        _staged.ShowAll(); // a kept tile still hidden from the last row comes back whole
        _tiles.Children.Clear();
        foreach (var tile in row) _tiles.Children.Add(tile);
        // The tiles past the screen's edge follow a few a frame (StagedTiles), so a key's frame
        // lays out only what can be seen.
        _staged.Hide(_tiles, T.Size.TileWideWidth, rowIndex: 0, perFrame: TilesPerFrame);
        _staged.ShowAfterFirstFrame(this);
    }

    private readonly StagedTiles _staged = new();

    /// <summary>The tiles still to come (tests).</summary>
    public StagedTiles Staged => _staged;

    /// <summary>The tiles past the screen's edge that come in each frame after a new row shows.</summary>
    private const int TilesPerFrame = 4;

    /// <summary>The row still waiting for its art is dropped: something else stands in its place now.</summary>
    private void ForgetNextRow()
    {
        _rowGeneration++;
        _nextRow = null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _staged.ShowAfterFirstFrame(this);
    }

    /// <summary>Recent searches (newest first, then Clear recent searches) or suggestions as chips: A
    /// types it in.</summary>
    private void ShowRecent(IReadOnlyList<string> recent, IReadOnlyList<string> suggestions)
    {
        _recent.Children.Clear();
        foreach (var q in recent.Count > 0 ? recent : suggestions)
        {
            var chip = new CouchChip { Content = q, Tag = RecentTag };
            HintText.SetActivate(chip, "Search");
            chip.Click += (_, _) => SearchFor(q);
            _recent.Children.Add(chip);
        }
        if (recent.Count > 0)
        {
            var clear = new CouchChip { Content = "Clear recent searches", Tag = ClearTag };
            HintText.SetActivate(clear, "Clear");
            clear.Click += (_, _) => ClearRecent();
            _recent.Children.Add(clear);
        }
        _recentRow.IsVisible = _recent.Children.Count > 0;
    }

    /// <summary>Tags of the recent-search chips and of Clear recent searches.</summary>
    public const string RecentTag = "recent-search", ClearTag = "clear-recent";

    /// <summary>A recent search or suggestion pressed: it is typed into the field, and the results
    /// follow.</summary>
    public void SearchFor(string query)
    {
        _ctx.Log.Information("{Line:l}", $"search: a recent search or suggestion again ({query.Length} letters)");
        Keyboard.Clear();
        Keyboard.TypeText(query);
        if (!_ctx.Capture) Dispatcher.UIThread.Post(FocusFirstResult, DispatcherPriority.Background);
    }

    /// <summary>Clear recent searches: all of them go, and the cursor goes back to the keyboard.</summary>
    public void ClearRecent()
    {
        _ctx.Recent.ClearRecentSearches();
        _ctx.Log.Information("{Line:l}", "search: recent searches cleared");
        Refresh();
        if (!_ctx.Capture) Keyboard.FocusKey();
    }

    private void Remember(string query)
    {
        _ctx.Recent.RememberSearch(query);
        _ctx.Log.Information("{Line:l}", $"search: remembered a search ({_ctx.Recent.RecentSearches().Count} kept)");
    }

    /// <summary>Clear search (nothing found): the field empties and the cursor goes back to the
    /// keyboard.</summary>
    private void OnEmptyAction(EmptyAction action)
    {
        if (action == EmptyAction.ShowAll)
        {
            _ctx.Log.Information("{Line:l}", "search: filters cleared from the nothing-found notice");
            _filter = SearchFilter.None;
            Refresh();
            if (!_ctx.Capture) Keyboard.FocusKey();
            return;
        }
        if (action != EmptyAction.ClearSearch) return;
        _ctx.Log.Information("{Line:l}", "search: cleared from the nothing-found notice");
        Keyboard.Clear();
        if (!_ctx.Capture) Keyboard.FocusKey();
    }

    private bool OnKeyboardRightEdge()
    {
        if (!Keyboard.HasFocus || FocusController.Focused(this) is not Control key) return false;
        var right = key.TranslatePoint(new Point(key.Bounds.Width, 0), Keyboard);
        return right is { } p && p.X >= Keyboard.Bounds.Width - T.Size.KeyGap;
    }

    private void FocusFirstResult()
    {
        ShowNextRow(); // the results just found, not the row before them
        if (_results.IsVisible && _tiles.Children.FirstOrDefault() is CouchTile t) t.Focus(NavigationMethod.Directional);
        else if (_recentRow.IsVisible && _recent.Children.FirstOrDefault() is CouchChip c) c.Focus(NavigationMethod.Directional);
        else if (_empty.Content is Control notice && notice.GetVisualDescendants().OfType<CouchButton>().FirstOrDefault() is { } b) b.Focus(NavigationMethod.Directional);
    }
}

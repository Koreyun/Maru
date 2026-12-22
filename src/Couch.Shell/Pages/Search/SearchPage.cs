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
/// Host/SearchFrame lays it out: the keyboard, what is typed and the filters beside it, and the
/// covers found on the floor. Down from the keyboard reaches the covers, Right from its edge the
/// filters; Done jumps straight to the first cover.
/// </summary>
public sealed class SearchPage : KeptPage, IInitialFocus, INavActionHandler, ITextInputTarget, IButtonHints, IWordsByHintBar
{
    private readonly SearchContext _ctx;
    private readonly SearchIndex _index;
    private readonly CouchTextField _field;
    private readonly WrapPanel _chips = new();
    private readonly FloorShelf _shelf = new(T.Floor.Found, T.Floor.HomeLineY, line: false);
    private readonly SearchFrame _frame;
    // What was found, in sentence case, where Home names its shelves.
    private readonly TextBlock _count = new();
    private readonly List<(FilterChip Chip, CouchChip View)> _chipViews = [];
    // With the field empty: recent searches (or suggestions) as chips, in the results' place.
    private readonly StackPanel _recent = new() { Orientation = Orientation.Horizontal, Spacing = T.Floor.GamesChipGap };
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
            var view = new CouchChip { Content = chip.Label, Classes = { "view" } };
            view.Click += (_, _) => { _filter = chip.Press(_filter); Refresh(); };
            _chipViews.Add((chip, view));
            _chips.Children.Add(view);
        }

        _recentRow = PageParts.ChipRow(_recent, 0);
        _recentRow.IsVisible = false;
        _recentRow.Margin = new Thickness(0, T.Space.L - T.Focus.GlowRoomTop, 0, 0);
        _empty.Margin = new Thickness(T.SafeArea.Horizontal, 0, 0, 0);
        _frame = new SearchFrame(ShellRoutes.Search, new StatusCorner(ctx.Capture, ctx.Log), Keyboard, _field, _chips, _count, _shelf, _recentRow, _empty);
        Content = ScreenCanvas.Wrap(_frame);

        // Whatever gets focus glides to a comfortable place (Host/FocusScroller).
        FocusScroller.Attach(this);
        Refresh();
        ctx.Log.Information("{Line:l}", $"search: opened with {_index.Count} items, {_chipViews.Count} filters in {System.Diagnostics.Stopwatch.GetElapsedTime(opening).TotalMilliseconds:0.0} ms");
    }

    public OnScreenKeyboard Keyboard { get; }

    /// <summary>The cursor starts on the keyboard's first letter.</summary>
    public InputElement? InitialFocus => Keyboard.StartKey;

    private bool _started;

    protected override void Wake()
    {
        if (_started) return;
        _started = true;
        if (!_ctx.Capture) Dispatcher.UIThread.Post(() => Keyboard.FocusKey(), DispatcherPriority.Loaded);
    }

    /// <summary>The top tabs, beside the keyboard (tests).</summary>
    public CouchTabBar Tabs => _frame.Tabs;

    /// <summary>The covers found (tests).</summary>
    public FloorShelf Shelf => _shelf;

    Rect? IWordsByHintBar.WordsByHintBar => _shelf.IsVisible && _shelf.ShownName.Length > 0 ? _shelf.NameBox : null;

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
        if (action == NavAction.Right && _frame.LeaveKeyboardRight()) return true;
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
            // No medallion: it stands between the count's line and the floor.
            notice.Classes.Add("compact");
            _empty.Content = notice;
        }
        else _empty.Content = null;
        _empty.IsVisible = empty is not null;
        _shelf.IsVisible = empty is null && !_recentRow.IsVisible;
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
            HintText.SetActivate(tile, "Details"); // a game, film or show opens its page, as on every tile
            tile.Click += (_, _) =>
            {
                if (Keyboard.Text.Trim().Length > 0) Remember(Keyboard.Text);
                _ctx.Open(item);
            };
            ReadyPage.SetOpens(tile, item.Kind == SearchKind.Game ? new OpenGame(item.Id) : SearchSources.MediaTargetFor(item));
            _tileFor[item.Id] = tile;
            row.Add(tile);
            bool counts = i < TilesOnScreen && !string.IsNullOrEmpty(item.Picture) && !_ctx.Capture;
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
        if (_shelf.Covers.SequenceEqual(row)) return;
        FocusScroller.ToStart(_shelf.Scroller); // new results start at the best match, wherever the last row was left
        _staged.ShowAll(); // a kept tile still hidden from the last row comes back whole
        _shelf.SetCovers(row);
        // The tiles past the screen's edge follow a few a frame (StagedTiles), so a key's frame
        // lays out only what can be seen.
        _staged.Hide(_shelf.Row, T.Floor.Found.Width, rowIndex: 0, perFrame: TilesPerFrame);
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

    private void FocusFirstResult()
    {
        ShowNextRow(); // the results just found, not the row before them
        if (_shelf.IsVisible && _shelf.Covers.FirstOrDefault() is CouchTile t) t.Focus(NavigationMethod.Directional);
        else if (_recentRow.IsVisible && _recent.Children.FirstOrDefault() is CouchChip c) c.Focus(NavigationMethod.Directional);
        else if (_empty.Content is Control notice && notice.GetVisualDescendants().OfType<CouchButton>().FirstOrDefault() is { } b) b.Focus(NavigationMethod.Directional);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Home;

/// <summary>
/// The shell's start page: the risen game or film fills the screen with its picture (its logo or
/// name, one line about it, Play, Details and "+"), and below it covers stand on a floor, one
/// shelf at a time (HomeViewModel): Continue (games, films stopped part-way, next episodes: A
/// plays or resumes; X has Details, Mark as watched and Remove from Continue), then Recently
/// added to Games and to Watch, each ending with See all to its space. Laid out and moved by
/// Host/FloorHome. Rebuilt when the games library changes
/// (a scan finished, a game ended), when the films library changes and after Remove from Continue.
/// </summary>
public sealed class HomePage : KeptPage, IOptionsSource, IWordsByHintBar, IInkFoot, IGoesToTop, IInitialFocus, Couch.Shell.Input.INavActionHandler
{
    private readonly GamesContext _ctx;
    private readonly HomeViewModel _vm;
    private readonly TopShelf _shelf = new();
    private readonly FloorHome _layout;
    private readonly GameShelf _gameShelf;
    private readonly ShelfSettler _filmSettle;
    private readonly HomeStatus _status;
    private readonly ContentControl _empty = new() { IsVisible = false };
    private readonly ContentControl _note = new() { IsVisible = false, Focusable = false };
    // The pads' batteries and the time, quiet, in the top right corner; the quiet note goes under them.
    private readonly StatusCorner _corner;
    // The tabs: where LB and RB go from Home.
    private readonly CouchTabBar _tabs = PageParts.TopTabs(ShellRoutes.Home);
    // Whose Home this is, above the pads, for any profile but Everyone.
    private readonly ContentControl _who = new() { IsVisible = false, Focusable = false, HorizontalAlignment = HorizontalAlignment.Right };
    private int _builtVersion = -1, _builtFilmVersion = -1, _builtWishlistVersion = -1;
    private bool _rebuildPosted;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, HomeContinueItem> _continueTiles = new();
    // What the page shows for each cover (its picture, words and buttons) while it is the risen one.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Action> _shows = new();
    private bool _showingFilm;
    private string? _lastKey;
    private string? _firstContinueKey;

    // The games' and apps' tiles of the last build, by row and item. When only the films changed
    // (they arrive just after Maru's first frame), those tiles are moved into the new rows as they
    // are instead of made again: a new tile applies its template and decodes nothing new, but
    // measuring a whole Home of fresh tiles was a 130 to 160 ms stall right after the first frame.
    private Dictionary<string, Control> _kept = new(StringComparer.Ordinal);
    private Dictionary<string, Control> _keeping = new(StringComparer.Ordinal);
    private bool _reuse;
    private IHomeFilms? _builtWith; // what the last build took its films from (the read ahead, or the library)

    /// <summary>A tile from the last build under this key when only the films changed, taken off its
    /// old row; else a new one.</summary>
    private T Kept<T>(string key, Func<T> make) where T : Control
    {
        if (_reuse && _kept.Remove(key, out var old) && old is T tile)
        {
            FloorShelf.Detach(tile);
            tile.ClearValue(Avalonia.Visual.RenderTransformProperty); // no lift or tilt carried over from where it was
            _keeping[key] = tile;
            return tile;
        }
        var made = make();
        _keeping[key] = made;
        return made;
    }

    /// <summary>For tests: how many tiles the last build moved over instead of making again.</summary>
    public int TilesKeptLastBuild { get; private set; }

    /// <summary>Whether the last build had Play together (a second pad), so only a change in that
    /// builds again.</summary>
    private bool _builtTogether;
    private int _filmRequest;

    /// <param name="status">What is not working right now (the quiet note); none in screenshots and
    /// most tests.</param>
    public HomePage(GamesContext ctx, HomeStatus? status = null)
    {
        _ctx = ctx;
        _status = status ?? HomeStatus.None();
        _vm = new HomeViewModel(ctx.Library, films: ctx.Films, removals: ctx.Continue, apps: ctx.Apps, profile: ctx.Profile,
            pads: () => ShellPads.Current.Pads.Count, outThisWeek: () => ctx.Wishlist.Picks);
        // The shelf's art, blurred, lies under the whole page; glass on the page frosts it.
        _shelf.Ambient = true;
        _shelf.Instant = ctx.Capture;
        _gameShelf = new GameShelf(ctx, _shelf);
        _gameShelf.Played += id => _lastKey = id;
        _filmSettle = new ShelfSettler { Instant = ctx.Capture };
        _gameShelf.Buttons.MorePressed += OpenOptions;
        _gameShelf.Buttons.Follow(this);
        _layout = new FloorHome(_shelf) { Instant = ctx.Capture };
        _layout.CoverShown += cover => { if (_shows.TryGetValue(cover, out var show)) show(); };
        // With nothing to show, one notice stands in the middle of the page (the one placement
        // of every empty state); a problem that does not stop the page is the quiet note.
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.Margin = new Thickness(0, T.SafeArea.Vertical, 0, T.Size.HintBarReserve);
        _corner = new StatusCorner(ctx.Capture, ctx.Log);
        var corner = new StackPanel
        {
            Spacing = T.Space.M,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                _who,
                _corner,
                _note,
            },
        };
        // The top tabs at the top left, always there; the corner on their line at the right, or
        // under them when both do not fit.
        var top = new TabBarRow(_tabs, corner) { Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0), Ink = true };
        var root = new Panel { Children = { _layout, _empty, top } };
        Design.Controls.Frost.SetSource(root, _shelf.Frost);
        Content = ScreenCanvas.Wrap(root);
        Ui.KeepFocusInView(this);
        Build();
    }

    /// <summary>The top tabs (tests and screenshots).</summary>
    public CouchTabBar Tabs => _tabs;

    /// <summary>The shelf and rows (tests and screenshots read where they stand).</summary>
    public FloorHome Layout => _layout;
    Rect? IWordsByHintBar.WordsByHintBar => _layout.NameBox;

    /// <summary>Up between the covers and the buttons over them, on every shelf (FloorHome).</summary>
    public bool HandleAction(Couch.Shell.Input.NavAction action) => _layout.IsVisible && _layout.HandleAction(action);

    /// <summary>The buttons, also from a lower shelf: the first shelf's covers, out of view over it, are the top-most by layout then.</summary>
    Avalonia.Input.InputElement? IInitialFocus.InitialFocus => _layout.IsVisible && ReferenceEquals(_shelf.Content, _gameShelf.Buttons.View)
        ? _gameShelf.Buttons.Row.Children.FirstOrDefault(b => b.IsVisible && b.IsEnabled) : null;

    bool IGoesToTop.BelowTop => _layout.BelowTop;
    void IGoesToTop.ToTop() => _layout.ToTop();

    /// <summary>The shelf's game swaps (tests).</summary>
    public GameShelf Shelf => _gameShelf;

    /// <summary>Which look Home has now (tests).</summary>
    public HomeLook Look => _vm.Look;

    /// <summary>The notice in place of the rows, or null (tests).</summary>
    public CouchNotice? EmptyNotice => _empty.IsVisible ? _empty.Content as CouchNotice : null;

    /// <summary>The pads' battery corner (tests and screenshots).</summary>
    public StackPanel PadCorner => _corner.Pads;

    /// <summary>The clock beside the pads (tests and screenshots).</summary>
    public CornerClock Clock => _corner.Clock;

    /// <summary>Whether the clock shows, for this page alone (screenshots and tests); null: the setting.</summary>
    public bool? ShowsClock { get => _corner.ShowsClock; set => _corner.ShowsClock = value; }

    /// <summary>The quiet note, or null (tests).</summary>
    public StatusNote? Note { get; private set; }

    /// <summary>
    /// X on a Continue tile: Play from start (a film or episode stopped part-way), Details (an
    /// episode's is Go to show), Mark as watched (a film or episode), Remove from Continue.
    /// X on another game tile, or on the shelf's buttons (the featured game): Play, Details,
    /// Favourite, Add to collection, Hide.
    /// </summary>
    public (string Title, IReadOnlyList<MenuChoice> Choices)? OptionsFor(Avalonia.Input.InputElement focused)
    {
        // The buttons over the floor act for the risen cover: "+" and X there offer what X on it does.
        bool onButtons = _shelf.IsVisualAncestorOf(focused as Avalonia.Visual);
        var cover = onButtons ? _layout.CurrentCover : focused as Control;
        if (cover is not null && _continueTiles.TryGetValue(cover, out var item))
        {
            var choices = ContinueChoices(item);
            return (item.Title, onButtons && item.Game is { } game ? [.. choices, .. GameOptions.Choices(_ctx, game, details: false, origin: focused as Control)] : choices);
        }
        return GameOptions.For(_ctx, focused, fallbackId: onButtons && !_showingFilm ? _gameShelf.GameId : null);
    }

    /// <summary>"+" beside Details: the shown item's options, the same sheet as X.</summary>
    private void OpenOptions()
    {
        var more = _gameShelf.Buttons.More;
        if (OptionsFor(more) is { Choices.Count: > 0 } options) Sheets.Open(more, "Options", options.Title, options.Choices);
    }

    public const string RemoveFromContinue = "Remove from Continue", MarkAsWatched = "Mark as watched";

    /// <summary>The Continue tile's X options (A already plays or resumes it).</summary>
    public IReadOnlyList<MenuChoice> ContinueChoices(HomeContinueItem item)
    {
        var list = new List<MenuChoice>();
        if (item.Game is { } game)
            list.Add(new("Details", "IconInfo", () => _ctx.Navigate(ShellRoutes.GameDetails, game.Id)));
        else if (item.Film is { } film && _ctx.Films() is { } films)
        {
            if (film.FromStartTarget is { } start) list.Add(new("Play from start", "IconRestart", () => films.Open(film with { Target = start })));
            if (film.DetailsTarget is not null) list.Add(new(Media.ContinueTile.DetailsLabel(item.About.Kind), "IconInfo", () => films.OpenDetails(film)));
            if (film.WatchTarget is not null) list.Add(new(MarkAsWatched, "IconCheck", () => films.MarkWatched(film)));
        }
        list.Add(new(RemoveFromContinue, "IconClose", () => _ctx.Continue.Remove(item.About, _ctx.Library.UtcNow)));
        return list;
    }

    protected override void Wake()
    {
        _ctx.Library.Changed += OnLibraryChanged;
        _ctx.FilmChanges.Updated += OnFilmsChanged;
        _ctx.Continue.Changed += OnLibraryChanged;
        _ctx.Wishlist.Changed += OnLibraryChanged;
        _status.Changed += ShowNote;
        ShellPads.Changed += ShowPads;
        Apps.WebAppsShell.IconsChanged += OnAppIconsChanged;
        ShowPads();
        // Away (a film played, a game ran): built again only if a library changed meanwhile.
        if (_ctx.Steam is { } steam) steam.Changed += OnSteamChanged;
        ForgetUpdateTiles();
        // Icons that came while another page was open: this page was not listening then.
        if (_iconsSeen != Apps.WebAppsShell.IconsVersion) { OnAppIconsChanged(); return; }
        if (_builtVersion != _ctx.Library.Version || UpdatesChanged || _builtFilmVersion != _ctx.FilmChanges.Version || _builtWishlistVersion != _ctx.Wishlist.Version)
        {
            if (LeaveAsItIs()) return;
            Rebuild();
        }
        else ShowNote();
    }

    protected override void Sleep()
    {
        _ctx.Library.Changed -= OnLibraryChanged;
        if (_ctx.Steam is { } steam) steam.Changed -= OnSteamChanged;
        _ctx.FilmChanges.Updated -= OnFilmsChanged;
        _ctx.Continue.Changed -= OnLibraryChanged;
        _ctx.Wishlist.Changed -= OnLibraryChanged;
        _status.Changed -= ShowNote;
        ShellPads.Changed -= ShowPads;
        Apps.WebAppsShell.IconsChanged -= OnAppIconsChanged;
    }

    private void OnLibraryChanged() => Rebuild();

    /// <summary>The apps' icons this page has drawn (WebAppsShell.IconsVersion).</summary>
    private int _iconsSeen = Apps.WebAppsShell.IconsVersion;

    /// <summary>The games with an update waiting in Steam when the covers were made.</summary>
    private HashSet<string> _builtUpdates = [];

    private HashSet<string> Updates() => _ctx.Steam is not { } steam ? []
        : [.. _ctx.Library.Games.Where(steam.UpdatePending).Select(g => g.Id)];

    private bool UpdatesChanged => _ctx.Steam is not null && !_builtUpdates.SetEquals(Updates());

    /// <summary>Steam's files are read just after Home's first frame, so an update waiting is known
    /// only then: the covers it changes are made again, the rest stay.</summary>
    private void OnSteamChanged()
    {
        if (!UpdatesChanged) return;
        ForgetUpdateTiles();
        Rebuild();
    }

    /// <summary>The covers whose update badge came or went are not carried over to the next build.</summary>
    private void ForgetUpdateTiles()
    {
        if (_ctx.Steam is null) return;
        var other = new HashSet<string>(_builtUpdates);
        other.SymmetricExceptWith(Updates());
        if (other.Count == 0) return;
        foreach (var key in _kept.Keys.Where(k => k.IndexOf('|') is >= 0 and var at && other.Contains(k[(at + 1)..])).ToList()) _kept.Remove(key);
    }

    /// <summary>Apps got their icons by themselves (WebAppsShell): their tiles are made again with
    /// them.</summary>
    private void OnAppIconsChanged()
    {
        _iconsSeen = Apps.WebAppsShell.IconsVersion;
        foreach (var key in _kept.Keys.Where(k => k.StartsWith("app|", StringComparison.Ordinal)).ToList()) _kept.Remove(key);
        Rebuild();
    }

    /// <summary>
    /// The films library changed while Home is shown (it opened after Home was built, a scan
    /// finished, a mark from X): built again once, after the burst (a scan's changes, a mark's
    /// save), at the interface thread's next quiet moment.
    /// </summary>
    private void OnFilmsChanged()
    {
        if (_ctx.Capture) { Rebuild(); return; }
        if (_rebuildPosted) return;
        _rebuildPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildPosted = false;
            if (!Awake) return; // away: waking compares the versions
            if (_builtFilmVersion == _ctx.FilmChanges.Version) return;
            // Built with the films read ahead, and the only change since is the library opening:
            // it holds what was read (one read, moments earlier), so nothing on screen changes.
            if (_builtWith is PreloadedHomeFilms ahead && _ctx.FilmChanges.Version == _builtFilmVersion + 1
                && _ctx.FilmChanges.Last == Media.MediaChanges.LibraryOpened && _builtVersion == _ctx.Library.Version)
            {
                _builtFilmVersion = _ctx.FilmChanges.Version;
                _builtWith = null;
                ahead.Attach();
                _ctx.Log.Information("{Line:l}", "home: the media library opened with the films read ahead; Home is left as it is");
                return;
            }
            var took = System.Diagnostics.Stopwatch.StartNew();
            if (LeaveAsItIs())
            {
                _ctx.Log.Information("{Line:l}", $"home: films and shows changed ({_ctx.FilmChanges.Last}); nothing Home shows is different, left as it is ({took.ElapsedMilliseconds} ms)");
                return;
            }
            Rebuild();
            long built = took.ElapsedMilliseconds;
            // How long the interface thread was held, the layout of the new rows included (the next
            // quiet moment comes after it).
            Dispatcher.UIThread.Post(() => _ctx.Log.Information("{Line:l}",
                $"home: films and shows changed ({_ctx.FilmChanges.Last}); rows built again in {built} ms, laid out by {took.ElapsedMilliseconds} ms ({TilesKeptLastBuild} tiles kept)"),
                DispatcherPriority.Background);
        }, DispatcherPriority.Background);
    }

    /// <summary>The rows Home was built with, and rows just read for the next build (one read of the library for both).</summary>
    private IReadOnlyList<HomeRow> _builtRows = [], _read = [];

    /// <summary>
    /// Only the films changed, and in nothing Home shows, down to what A does: the rows stay. A cover
    /// whose picture could not be fetched (a server not reached yet) counts as a change: building
    /// again is what asks for it again. When false, the rows just read are the next build's.
    /// </summary>
    private bool LeaveAsItIs()
    {
        if (_builtRows.Count == 0 || _builtVersion != _ctx.Library.Version || _builtWishlistVersion != _ctx.Wishlist.Version
            || _builtTogether != _vm.Together || UpdatesChanged || _ctx.Films() is not { } films) return false;
        var rows = _vm.Rows;
        if (!HomeRowsSame.Same(_builtRows, rows)
            || rows.SelectMany(r => r.Films.Concat(r.Continue.Select(c => c.Film).OfType<HomeFilm>())).Any(films.ArtFailed))
        {
            _read = rows;
            return false;
        }
        _builtFilmVersion = _ctx.FilmChanges.Version;
        (_builtWith as PreloadedHomeFilms)?.Attach();
        _builtWith = null;
        ShowNote();
        ShowWho();
        return true;
    }

    /// <summary>Builds again, keeping the cursor on the same item if it is still there.</summary>
    private void Rebuild()
    {
        // Coming back from a game (the library changes: play time, last played), focus lands on
        // the game you launched, even though the window had no focus while it ran.
        var focusedNow = FocusController.Focused(this) as Control;
        // On the shelf's own buttons (where Home starts, FocusController.StartOf): focus stays
        // there. Moving it into a row made the first B say "Back to top" instead of "Return home",
        // and swapped the shelf for whatever led Continue in Maru's first second.
        bool onShelf = focusedNow is { Tag: null } && _shelf.IsVisualAncestorOf(focusedNow);
        string? focusedKey = focusedNow?.Tag as string ?? _lastKey;
        bool shown = FocusController.Focused(this) is not null || TopLevel.GetTopLevel(this) is not null;
        // Where the focused tile stood, so focus can go to its neighbour if its game went.
        var before = shown ? Ui.TileOrder(this) : [];
        string? firstBefore = _firstContinueKey;
        var place = Ui.PlaceOf(this, _layout.RowBlocks, _layout.FocusedRow);
        if (place is { Live: false } && !string.Equals(place.Tag, _lastKey, StringComparison.OrdinalIgnoreCase)) place = null;
        // The first of Continue follows its own rule below.
        if (place is { Row: HomeViewModel.Continue } && string.Equals(place.Tag, firstBefore, StringComparison.OrdinalIgnoreCase)) place = null;
        Build();
        if (onShelf && shown && !_ctx.Capture)
        {
            Dispatcher.UIThread.Post(() => KeptFocus.WhenInFront(this, () =>
            {
                if (focusedNow!.IsEffectivelyVisible && this.IsVisualAncestorOf(focusedNow) && focusedNow.Focus(Avalonia.Input.NavigationMethod.Directional)) return;
                FocusController.FocusInitial(this, null);
            }), DispatcherPriority.Background);
            return;
        }
        // On the row's first tile (where Home starts), or nothing chosen yet: the first tile
        // again, whatever it is now. Keeping the old one when the films arrived after Home was
        // built (Maru just started) scrolled the row past a film watched since: Sinners,
        // 2026-11-19, was first and sat off the left edge behind the most recent game.
        if (focusedKey is null || string.Equals(focusedKey, firstBefore, StringComparison.OrdinalIgnoreCase))
            focusedKey = _firstContinueKey ?? focusedKey ?? _vm.Featured?.Id;
        if (shown && !_ctx.Capture)
            Dispatcher.UIThread.Post(() => KeptFocus.WhenInFront(this, () => { if (place is not null && Ui.FocusPlace(_layout.RowBlocks, place)) return; if (!Ui.FocusGameOrNeighbour(this, focusedKey, before)) FocusController.FocusInitial(this, null); }), DispatcherPriority.Background);
    }

    /// <summary>The profile in use in the corner (its picture and name, "Kids" under a Kids profile);
    /// nothing for Everyone.</summary>
    private void ShowWho()
    {
        var scope = _ctx.Profile?.Invoke();
        _who.IsVisible = scope is { IsEveryone: false };
        if (scope is not { IsEveryone: false }) { _who.Content = null; return; }
        var name = Ui.Text(scope.Profile.Name, "subtitle");
        name.VerticalAlignment = VerticalAlignment.Center;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name } };
        if (scope.Kids) words.Children.Add(Ui.Text("Kids", "caption secondary"));
        _who.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = T.Space.M,
            Children = { words, new CouchAvatarBadge(scope.Profile.Picture) },
        };
    }

    private void Build()
    {
        // Only the films changed since the last build (the games' library is the same): the
        // games' and apps' tiles carry over.
        _reuse = _builtVersion == _ctx.Library.Version && _builtVersion >= 0 && !_ctx.Capture;
        _keeping = new(StringComparer.Ordinal);
        int keptBefore = _kept.Count;
        _builtVersion = _ctx.Library.Version;
        _builtUpdates = Updates();
        _builtFilmVersion = _ctx.FilmChanges.Version;
        _builtWishlistVersion = _ctx.Wishlist.Version;
        _firstContinueKey = null;
        _builtTogether = _vm.Together;
        var rows = new List<(string, IReadOnlyList<Control>)>();
        var films = _ctx.Films();
        _builtWith = films;
        ShowNote();
        ShowWho();
        var read = _read.Count > 0 ? _read : _vm.Rows;
        _read = [];
        _builtRows = read;
        var look = _vm.LookOf(read);
        _empty.Content = _vm.EmptyOf(look) is { } empty ? EmptyStateView.Build(empty, OnEmptyAction) : null;
        _empty.IsVisible = _empty.Content is not null;
        _layout.IsVisible = !_empty.IsVisible;
        if (look == HomeLook.FirstScan)
        {
            // The first look for games: rows of placeholders where the rows will be, so nothing
            // moves when they arrive; no spinner.
            foreach (var title in HomeViewModel.FirstScanRows) rows.Add((title, EmptyStateView.FloorPlaceholders(T.Floor.Home)));
        }
        foreach (var row in read)
        {
            var tiles = new List<Control>();
            if (row.IsContinue)
            {
                // Games, films and episodes in one row, the same wide tile; no See all (each space keeps
                // its own Continue row).
                foreach (var item in row.Continue)
                {
                    Control? tile = item.Game is { } g ? Kept("continue|" + g.Id, () => ContinueGameTile(g)) : item.Film is { } f && films is not null ? FilmTile(f, films) : null;
                    if (tile is null) continue;
                    _continueTiles.AddOrUpdate(tile, item);
                    tiles.Add(tile);
                }
                if (tiles.Count > 0) rows.Add((row.Title, tiles));
                _firstContinueKey = (tiles.Count > 0 ? tiles[0] : null)?.Tag as string;
                // What Continue holds, so a tile reported missing can be checked against the log.
                _ctx.Log.Debug("{Line:l}", $"home: Continue ({(films is null ? "no films yet" : "films in")}): {string.Join(", ", row.Continue.Select(i => i.About.Key))}");
                continue;
            }
            if (row.IsApps)
            {
                // The web apps: every one is here, so no See all.
                foreach (var app in row.Apps) tiles.Add(Kept("app|" + app.Id, () => AppTile(app)));
                rows.Add((row.Title, tiles));
                continue;
            }
            if (row.IsWishlist)
            {
                // Out this week: the store's games, so no See all (the whole wishlist is Steam's).
                foreach (var pick in row.Wishlist) tiles.Add(Kept("wish|" + pick.Game.AppId + "|" + pick.When + (_ctx.Wishlist.ArtFor(pick.Game.AppId) is null ? "" : "|art"), () => WishlistTile(pick)));
                rows.Add((row.Title, tiles));
                continue;
            }
            if (row.IsFilms && films is not null)
            {
                foreach (var film in row.Films) tiles.Add(FilmTile(film, films));
                tiles.Add(Ui.FloorSeeAll("In Watch", films.OpenSpace));
                rows.Add((row.Title, tiles));
                continue;
            }
            foreach (var game in row.Games)
            {
                string key = row.Title + "|" + game.Id;
                if (_reuse && _kept.ContainsKey(key)) { tiles.Add(Kept<Control>(key, () => throw new InvalidOperationException())); continue; }
                var tile = Kept(key, () => Ui.FloorCover(game, _ctx, T.Floor.Home));
                _shows.AddOrUpdate(tile, () => ShowGame(game));
                HintText.SetActivate(tile, "Details");
                tile.Click += (_, _) => _ctx.Navigate(ShellRoutes.GameDetails, game.Id);
                ReadyPage.SetOpens(tile, new OpenGame(game.Id));
                tiles.Add(tile);
            }
            // Every row ends with a way into its space, where the rest of the library is.
            tiles.Add(Ui.FloorSeeAll("In Games", () => _ctx.Navigate(ShellRoutes.Games, null)));
            rows.Add((row.Title, tiles));
        }
        TilesKeptLastBuild = _reuse ? keptBefore - _kept.Count : 0;
        _kept = _keeping;
        string? shown = _lastKey ?? _vm.Featured?.Id;
        _layout.SetRows(rows, shown);
        // The risen cover's picture: the one that had focus last, else the featured game's. On the
        // buttons of a lower shelf always the cover's there, which they act for.
        if ((_layout.BelowTop || shown is not null && !string.Equals(shown, _vm.Featured?.Id, StringComparison.OrdinalIgnoreCase))
            && _layout.CurrentCover is { } cover && _shows.TryGetValue(cover, out var show)) show();
        else ShowFeatured();
        _vm.ForgetSpentRemovals();
    }

    /// <summary>The page shows this game: its picture, its words and Play.</summary>
    private void ShowGame(Couch.Library.Games.Game game)
    {
        _lastKey = game.Id;
        _showingFilm = false;
        _filmRequest++;
        _filmSettle.Cancel(); // a film still waiting to show would cover this one
        _vm.Feature(game);
        _gameShelf.Show(game);
    }

    /// <summary>A game in Continue: the same cover as every game's, and A plays it (Details when
    /// it cannot be played from here).</summary>
    private CouchTile ContinueGameTile(Couch.Library.Games.Game game)
    {
        var tile = Ui.FloorCover(game, _ctx, T.Floor.Home);
        bool playable = _ctx.Play is not null && game.Installed && !game.Launch.IsEmpty;
        _shows.AddOrUpdate(tile, () => ShowGame(game));
        HintText.SetActivate(tile, playable ? "Play" : "Details");
        tile.Click += (_, _) =>
        {
            if (playable && _ctx.Play is { IsPlaying: false } play)
            {
                _lastKey = game.Id;
                _ctx.Log.Information("{Line:l}", $"home: play {game.Id} from Continue");
                _ = play.PlayAsync(game);
            }
            else if (!playable) _ctx.Navigate(ShellRoutes.GameDetails, game.Id);
        };
        return tile;
    }

    /// <summary>What every web app's tile says under its name, and its shelf.</summary>
    public const string AppSubtitle = "Web app", AppDetails = "Web app · Opens in Microsoft Edge",
        AppDescription = "Opens full screen. Hold View and Start for the menu and the way back.";

    /// <summary>
    /// The shelf's line in the words of the pad in use (the PS button and Create + Options on a
    /// PlayStation pad); with no controller connected it names no buttons (CouchHintBar.PadOnly's rule).
    /// </summary>
    public static string AppDescriptionFor(Couch.Core.Input.PadFamily family, bool padConnected) => !padConnected
            || Design.ControllerFeel.QuickMenuButtons == Couch.Core.Input.GamepadButtons.None
        ? "Opens full screen."
        : Design.ControllerFeel.QuickMenuButtons is var own && own != Couch.Core.QuickMenu.QuickMenuChord.Buttons
        ? $"Opens full screen. {(own == Couch.Core.Input.GamepadButtons.Guide ? "Press" : "Hold")} {new Couch.Core.Input.PadCombo(own).Words} for the menu and the way back."
        : $"Opens full screen. Hold {CouchButtonGlyph.WordFor(HintButton.View, family)} and {CouchButtonGlyph.WordFor(HintButton.Menu, family)} for the menu and the way back.";

    /// <summary>A web app: the design system's app tile (its icon or letter on its colour); A opens
    /// it through the Play controller, like a game.</summary>
    private CouchAppTile AppTile(Couch.Core.WebApps.WebApp app)
    {
        var tile = new CouchAppTile
        {
            Title = app.Name,
            Subtitle = AppSubtitle,
            Monogram = Couch.Core.WebApps.WebAppRules.Monogram(app.Name),
            Tint = app.Tint,
            Tag = app.GameId,
        };
        HintText.SetActivate(tile, "Open");
        if (app.IconFile is { } icon) _ctx.Covers.Now(icon, Couch.Core.Design.AppTileLook.IconSize, img => { if (img is not null) tile.Glyph = img; });
        _shows.AddOrUpdate(tile, () =>
        {
            _lastKey = app.GameId;
            ShowApp(app);
        });
        tile.Click += (_, _) => OpenApp(app);
        return tile;
    }

    private void OpenApp(Couch.Core.WebApps.WebApp app)
    {
        _lastKey = app.GameId;
        _ctx.Log.Information("{Line:l}", $"home: open the web app {app.Id}");
        _ctx.OpenApp(app);
    }

    /// <summary>The shelf for a web app: its name, what it is and how to come back; no art (the
    /// site's pictures are not ours).</summary>
    private void ShowApp(Couch.Core.WebApps.WebApp app)
    {
        _showingFilm = true; // not a game: X and the shelf's buttons have no game to act on
        _filmRequest++;
        _filmSettle.Cancel(); // a film still waiting to show would cover the app
        _gameShelf.Release();
        _shelf.Title = app.Name;
        _shelf.Details = AppDetails;
        _shelf.Rating = null;
        _shelf.Description = AppDescriptionFor(CouchButtonGlyph.Family, CouchHintBar.HintsShown);
        _shelf.Logo = null;
        _gameShelf.Buttons.Set(HeroButtons.Open, "Open", () => OpenApp(app), null, more: false);
        _shelf.Content = _gameShelf.Buttons.View;
        if (_gameShelf.ShownArt is null) return;
        _gameShelf.ShownArt = null;
        _shelf.ArtworkPath = null;
        _shelf.Source = null;
    }

    /// <summary>A wishlist game out this week: the same wide tile as a film's, its store picture,
    /// "Out Friday" under its name; A says where to find it (HomeWishlist.Open).</summary>
    private CouchMediaTile WishlistTile(Couch.Core.Browse.OutThisWeekPick pick)
    {
        var tile = new CouchMediaTile { Title = pick.Game.Name, Subtitle = pick.When, Tag = "wish|" + pick.Game.AppId };
        HintText.SetActivate(tile, "About");
        if (_ctx.Wishlist.ArtFor(pick.Game.AppId) is { } art) _ctx.Covers.Now(art, T.Size.TileWideWidth, img => tile.Source = img);
        _shows.AddOrUpdate(tile, () =>
        {
            _lastKey = "wish|" + pick.Game.AppId;
            ShowWishlistGame(pick);
        });
        tile.Click += (_, _) => _ctx.Wishlist.Open(pick);
        return tile;
    }

    /// <summary>What the shelf says for a wishlist game: its name and when it is out, its store
    /// picture behind; no game buttons (it is not in the library).</summary>
    public static string WishlistDetails(Couch.Core.Browse.OutThisWeekPick pick) => $"{pick.When} · On your Steam wishlist";

    private void ShowWishlistGame(Couch.Core.Browse.OutThisWeekPick pick)
    {
        _showingFilm = true; // not a library game: X and the shelf's buttons have no game to act on
        _filmRequest++;
        _filmSettle.Cancel();
        _gameShelf.Release();
        _shelf.Title = pick.Game.Name;
        _shelf.Details = WishlistDetails(pick);
        _shelf.Rating = null;
        _shelf.Description = null;
        _shelf.Logo = null;
        _gameShelf.Buttons.Set("About", "About", () => _ctx.Wishlist.Open(pick), null, more: false);
        _shelf.Content = _gameShelf.Buttons.View;
        // The store picture kept on this PC behind the shelf, as a film's art (none yet: the shelf's
        // art goes).
        string? art = _ctx.Wishlist.ArtFor(pick.Game.AppId);
        ShowArt(art, set => _ctx.Covers.Now(art, T.ReferenceWidth, set));
    }

    /// <summary>
    /// A film's (or wishlist game's) picture behind the shelf, for the request just made. It counts
    /// as shown only once it is there: marked when it was asked for, a second look at the same title
    /// (Home built again meanwhile, an episode beside its show) dropped the first answer and asked
    /// for no other, and one that failed was never asked for again.
    /// </summary>
    private void ShowArt(string? art, Action<Action<Avalonia.Media.IImage?>> load)
    {
        if (art is null)
        {
            if (_gameShelf.ShownArt is null) return;
            _gameShelf.ShownArt = null;
            _shelf.ArtworkPath = null;
            _shelf.Source = null;
            return;
        }
        if (art == _gameShelf.ShownArt) return;
        int request = _filmRequest;
        load(img =>
        {
            if (request != _filmRequest) return;
            _gameShelf.ShownArt = img is null ? null : art;
            _shelf.ArtworkPath = art;
            _shelf.Source = img;
        });
    }

    /// <summary>The notice's one action: refresh, or try the failed thing again.</summary>
    private void OnEmptyAction(EmptyAction action)
    {
        _ctx.Log.Information("{Line:l}", $"home: {action} from the notice");
        if (action == EmptyAction.TryAgain) _ = _ctx.Library.TryAgainAsync();
        else if (action == EmptyAction.RefreshLibrary) _ = _ctx.Library.RefreshAsync();
    }

    /// <summary>The quiet note for what is not working now (HomeStatus), or none.</summary>
    private void ShowNote()
    {
        var note = _status.Note(_ctx.Library);
        if (note == Note && _note.IsVisible == (note is not null)) return;
        Note = note;
        _note.Content = note is null ? null : EmptyStateView.Note(note);
        // The corner holds the safe-area margin for both the pads and the note.
        if (_note.Content is Control placed) placed.Margin = default;
        _note.IsVisible = note is not null;
        if (note is not null) _ctx.Log.Information("{Line:l}", $"home: note \"{note.Title}\"");
    }

    /// <summary>A pad came or went (the corner shows its battery by itself).</summary>
    private void ShowPads()
    {
        // A second pad came or went: Play together leads Home, or leaves it. Only then (a battery
        // step changes nothing here); the games' tiles are kept, so it is a cheap build.
        if (_vm.Together == _builtTogether) return;
        _ctx.Log.Information("{Line:l}", $"home: {ShellPads.Current.Pads.Count} pad(s) connected; Play together {(_vm.Together ? "leads Home" : "leaves Home")}");
        Rebuild();
    }

    /// <summary>A film, show or episode: its poster, the same size as a game's cover; A opens its
    /// page or plays on.</summary>
    private CouchMediaTile FilmTile(HomeFilm film, IHomeFilms films)
    {
        var tile = new CouchMediaTile { Title = film.Title, Subtitle = film.Subtitle, Tag = film.Key, Progress = film.Progress };
        if (film.Progress is not null) tile.Classes.Add("progress"); // how far it got stays on the poster
        HintText.SetActivate(tile, film.Plays ? "Play" : "Details");
        films.LoadArt(film, tile, img => tile.Source = img);
        _shows.AddOrUpdate(tile, () =>
        {
            _lastKey = film.Key;
            _gameShelf.Release();
            _filmSettle.Show(() => ShowFilm(film, films));
        });
        tile.Click += (_, _) => films.Open(film);
        ReadyPage.SetOpens(tile, Media.MediaNavigation.MadeAhead(film.Target));
        return tile;
    }

    /// <summary>The page shows this film: its art, its name or logo, its details, and the same buttons
    /// as a game's.</summary>
    private void ShowFilm(HomeFilm film, IHomeFilms films)
    {
        _showingFilm = true;
        _filmRequest++;
        _shelf.Title = film.Title;
        _shelf.Details = film.Details;
        _shelf.Rating = film.Rating;
        _shelf.Description = film.Description;
        _shelf.Logo = null;
        _gameShelf.Buttons.Set(film.Plays ? HeroButtons.Play : "Details", film.Plays ? "Play" : "Details", () => films.Open(film),
            film.Plays && film.DetailsTarget is not null ? () => films.OpenDetails(film) : null, more: film.About is not null);
        ReadyPage.SetOpens(_gameShelf.Buttons.Details, Media.MediaNavigation.MadeAhead(film.DetailsTarget));
        _shelf.Content = _gameShelf.Buttons.View;
        // The film's logo in place of its typed name (visual upgrade 3): no words while it is on its way.
        if (film.Logo is not null) films.LoadShelfLogo(film, _shelf.AwaitLogo());
        ShowArt(film.Art, set => films.LoadShelfArt(film, set));
    }

    /// <summary>The shelf shows the featured game, or says why there is none.</summary>
    private void ShowFeatured()
    {
        _showingFilm = false;
        _filmRequest++; // and a film's picture still on its way is no longer wanted
        _filmSettle.Cancel(); // a film still waiting to show would cover this one
        var shelf = _vm.Shelf;
        if (shelf.Game is { } game)
        {
            _gameShelf.ShowNow(game);
            return;
        }
        _gameShelf.Release();
        _shelf.Title = shelf.Title;
        _shelf.Details = shelf.Details;
        _shelf.Rating = null;
        _shelf.Description = shelf.Description;
        _shelf.Logo = null;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L };
        if (_ctx.Library.IsRefreshing)
        {
            // The first look for games: the placeholder rows say it; no spinner, nothing to press.
        }
        else if (_ctx.Library.Problem is not null)
        {
            actions.Children.Add(Ui.Button("Try again", () => _ = _ctx.Library.TryAgainAsync(), primary: true));
        }
        else if (_ctx.Library.CanRefresh)
        {
            actions.Children.Add(Ui.Button("Refresh library", () => _ = _ctx.Library.RefreshAsync(), primary: true));
        }
        _shelf.Content = actions;
    }
}

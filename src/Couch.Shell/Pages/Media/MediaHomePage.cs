using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// The Watch space (route <see cref="MediaRoute.Key"/>, the Watch tab), poster-led and
/// cinematic: the top shelf shows the focused film or show (its backdrop over the frosted
/// ambient backdrop, its name, one meta line of year, genres, runtime and rating with the
/// certification's badge, the synopsis) over rows of 2:3 posters (MediaHomeViewModel), small enough that
/// two whole rows show once focus is down in them (T.Size.TileShelf*). Laid out
/// and moved exactly like Home and Games (Host/HeroRows); the shelf's swap waits while the
/// stick is held (ShelfSettler). Rebuilt when a background scan finishes.
/// </summary>
public sealed class MediaHomePage : MediaPage, Host.IStaysUnder
{
    private readonly MediaHomeViewModel _vm;
    private readonly Backdrop _backdrop = new();
    private readonly TopShelf _shelf = new() { Ambient = true, FullBleed = true }; // visual upgrade 1
    private readonly Host.ShelfSettler _settle = new();
    private HeroRows? _layout;
    private string? _shelfArt;
    private readonly Host.StagedTiles _staged = new();
    private bool _builtOnce;

    /// <summary>The shelf and rows, once there is something to show (tests and screenshots).</summary>
    public HeroRows? Layout => _layout;

    public MediaHomePage(MediaShell shell) : base(shell)
    {
        _vm = new MediaHomeViewModel(shell.Library, shell.Rules, shell.UtcNow);
        _settle.Instant = shell.Capture;
        Shell.Scan.Finished += OnScanFinished;
    }

    private bool _covered;

    // Hidden under a film's page, it catches up when it is shown again (its stamp has the scan's state).
    private void OnScanFinished() { if (!_covered && TopLevel.GetTopLevel(this) is not null) Rebuild(); }

    void Host.IStaysUnder.Covered()
    {
        _covered = true;
        Host.ShelfPreviews.Current?.For(_shelf).OnScreen(false);
    }

    void Host.IStaysUnder.ShownAgain()
    {
        _covered = false;
        Host.ShelfPreviews.Current?.For(_shelf).OnScreen(true);
        RebuildIfChanged();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        // Re-subscribed when shown again (Build runs then too).
        Shell.Scan.Finished -= OnScanFinished;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Shell.Scan.Finished -= OnScanFinished;
        Shell.Scan.Finished += OnScanFinished;
        base.OnAttachedToVisualTree(e);
        _staged.ShowAfterFirstFrame(this);
    }

    /// <summary>The tiles still to come after the first frame (tests).</summary>
    public Host.StagedTiles Staged => _staged;

    /// <summary>
    /// Watch's rows change only with the library (a play state, a watched mark, a scan, an
    /// identify, the profile: MediaChanges) and the scan's state.
    /// </summary>
    protected override object? BuildStamp() => (Shell.Changes.Version, Shell.Scan.HasFolders || Shell.Remote ? (bool?)null : Shell.FoldersWaiting(), Shell.Scan.Status, Plex.PlexRow.Stamp());

    // The top tabs, as on Home: LB and RB keep showing where they go (not on a Plex server's own page, which no tab opens).
    private CouchTabBar? _tabs;

    /// <summary>The top tabs, or null on a Plex server's own page (tests).</summary>
    public CouchTabBar? Tabs => _tabs;

    protected override void Build()
    {
        BuildPage();
        if (Shell.Remote) return;
        _tabs ??= PageParts.TopTabs(ShellRoutes.Media, _shelf);
        _tabs.Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, 0, 0);
        (_tabs.Parent as Panel)?.Children.Remove(_tabs);
        Canvas.Children.Add(_tabs);
    }

    private void BuildPage()
    {
        // The first build comes as the page is first shown: the tiles past the screen's edge a frame
        // later (ShellStageRowTiles).
        bool stage = !_builtOnce && !Shell.Capture;
        _builtOnce = true;
        _staged.Clear();
        _vm.Load(Shell.Scan.HasFolders, Shell.Scan.Status is ScanStatus.Running or ScanStatus.NotStarted,
            failed: !Shell.Remote && Shell.Scan.Status == ScanStatus.Failed, foldersWaiting: !Shell.Scan.HasFolders && !Shell.Remote && Shell.FoldersWaiting());
        // On the shelf's own Play: it keeps its film (a scan ending under it changed what A would play).
        var onShelf = FocusController.Focused(this) is { } at && _shelf.IsVisualAncestorOf(at) ? _hero : null;
        Canvas.Children.Clear();
        Canvas.Children.Add(_backdrop);
        (_shelf.Parent as Panel)?.Children.Remove(_shelf);
        _layout = null;

        // A Plex server's own words for an empty page (Pages/Plex), else the media folders'.
        var empty = Shell.EmptyStates?.Invoke(_vm.State) ?? _vm.Empty;
        // The Plex servers this account is on, after the media folders' rows (not on a server's own page).
        var plex = Shell.Remote ? [] : Plex.PlexRow.Tiles();
        if (_vm.State == MediaHomeState.Scanning)
        {
            // The first look through the media folders: placeholder posters where the rows will
            // be (the layout of real rows, no spinner), under a shelf that says what is happening.
            _layout = new HeroRows(_shelf) { Instant = Shell.Capture };
            _shelf.Instant = Shell.Capture;
            _layout.SetRows([("Recently added", Host.EmptyStateView.PlaceholderRow(() => new CouchMediaTile { Classes = { "shelf" } }, T.Size.TileShelfWidth))]);
            _shelf.Title = empty!.Title;
            _shelf.Details = null;
            _shelf.Rating = null;
            _shelf.Description = empty.Text;
            _backdrop.Show(Shell.Artwork, null);
            Canvas.Children.Add(_layout);
            return;
        }
        if (_vm.State != MediaHomeState.Ready && plex.Count == 0)
        {
            _backdrop.Show(Shell.Artwork, null);
            Canvas.Children.Add(EmptyNotice(empty!));
            return;
        }

        var rows = new System.Collections.Generic.List<(string, Panel)>();
        var sections = _vm.State == MediaHomeState.Ready ? [.. _vm.Sections] : new System.Collections.Generic.List<MediaSection>();
        if (plex.Count > 0) sections.Add(new MediaSection(Plex.PlexRow.Title, SectionLook.Wide, plex));
        foreach (var section in sections)
        {
            bool wide = section.Look != SectionLook.Poster;
            var tiles = PageParts.TileRow();
            foreach (var item in section.Tiles)
            {
                var tile = Tile(item, wide, feature: section.Look == SectionLook.Feature, shelf: !wide);
                tile.DataContext = item;
                tiles.Children.Add(tile);
            }
            if (stage) _staged.Hide(tiles, section.Look == SectionLook.Feature ? T.Size.TileFeatureWidth : wide ? T.Size.TileWideWidth : T.Size.TileShelfWidth, rows.Count);
            rows.Add((section.Title, tiles));
        }
        (_shelf.Parent as Panel)?.Children.Remove(_shelf);
        _layout = new HeroRows(_shelf) { Instant = Shell.Capture };
        _shelf.Instant = Shell.Capture;
        _layout.SetRows(rows);
        _backdrop.IsVisible = false; // the shelf's ambient backdrop takes its place
        Canvas.Children.Add(_layout);
        Design.Controls.Frost.SetSource(Canvas, _shelf.Frost);

        ShowHero((onShelf is null ? null : sections.SelectMany(s => s.Tiles).FirstOrDefault(t => t.Kind == onShelf.Kind && t.Id == onShelf.Id)) ?? sections[0].Tiles[0]);
    }

    /// <summary>
    /// The shelf's actions, as on Home and in Games: a film's Play or Resume, a show's Up next, an
    /// episode's Play, then Details.
    /// Up from the first row reaches them.
    /// </summary>
    private Control? ShelfActions(MediaTileItem item)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L };
        switch (item.Kind)
        {
            case MediaTileKind.Film:
                var film = new FilmDetailsViewModel(Shell.Library, item.Id, Shell.Rules);
                film.Load();
                if (film.PageActions.FirstOrDefault(a => a.Target is Play) is { } play)
                    row.Children.Add(Button(play.Icon, play.Label, true, () => Go(play.Target), play.Target));
                row.Children.Add(Button("IconInfo", "Details", row.Children.Count == 0, () => Go(new OpenFilm(item.Id)), new OpenFilm(item.Id)));
                break;
            case MediaTileKind.Show:
                var show = new ShowViewModel(Shell.Library, item.Id, Shell.Rules);
                show.Load();
                if (show.UpNext is { } up) row.Children.Add(Button(up.Icon, up.Label, true, () => Go(up.Target), up.Target));
                row.Children.Add(Button("IconInfo", "Details", row.Children.Count == 0, () => Go(new OpenShow(item.Id)), new OpenShow(item.Id)));
                break;
            case MediaTileKind.Episode:
                row.Children.Add(Button("IconPlay", "Play", true, () => Go(item.Target), item.Target));
                break;
            case MediaTileKind.Plex:
                row.Children.Add(Button("IconChevron", item.Target is OpenPlex { MachineId: null } ? "Sign in" : "Open", true, () => Go(item.Target), item.Target));
                break;
            default:
                return null;
        }
        return row;
    }

    /// <summary>The shelf's swaps (tests).</summary>
    public Host.ShelfSettler Settle => _settle;

    protected override void OnFocused(Control focused)
    {
        if (focused.DataContext is MediaTileItem item) _settle.Show(() => ShowHero(item));
    }

    private string? _shelfLogo;

    /// <summary>The title's logo in place of its typed name (visual upgrade 3); no words while it is
    /// on its way (TopShelf.AwaitLogo).</summary>
    private void ShowLogo(string? logo)
    {
        if (logo == _shelfLogo) return;
        _shelfLogo = logo;
        _shelf.Logo = null;
        if (logo is null) return;
        Shell.Artwork.Now(logo, T.Size.ShelfLogoWidth, _shelf.AwaitLogo());
    }

    /// <summary>What the shelf shows, and its buttons act on.</summary>
    private MediaTileItem? _hero;

    private void ShowHero(MediaTileItem item)
    {
        // "All films" / "All shows" keep the art that was there.
        if (item.Kind is MediaTileKind.AllFilms or MediaTileKind.AllShows) return;
        _hero = item;
        // A film's own "-trailer" file plays behind the shelf once focus rests.
        if (Host.ShelfPreviews.Current is { } previews)
            previews.For(_shelf).Focus(item.Kind == MediaTileKind.Film && Shell.Library.Film(item.Id) is { } film
                ? Host.ShelfPreviews.Film(film.Id, film.Files.Select(f => f.Path).ToList()) : null);
        _shelf.Details = item.HeroDetails;
        _shelf.Title = item.Title;
        _shelf.Rating = item.HeroRating;
        _shelf.Description = item.HeroOverview;
        _shelf.Content = ShelfActions(item);
        ShowLogo(item.HeroLogo);
        string? art = item.Backdrop;
        if (art == _shelfArt) return;
        _shelfArt = art;
        // The old art stays until the new one is decoded, then cross-fades (ArtworkChange).
        if (art is null) { _shelf.ArtworkPath = null; _shelf.Source = null; return; }
        Shell.Artwork.Now(art, T.ReferenceWidth, img =>
        {
            if (_shelfArt != art) return;
            _shelf.ArtworkPath = art;
            _shelf.Source = img;
        });
    }
}

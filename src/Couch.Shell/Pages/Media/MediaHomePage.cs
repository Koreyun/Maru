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
/// Watch's Up next (<see cref="WatchPage"/>), on Home's own stage: the risen film or show fills the screen with its backdrop (its logo or name, one line of year,
/// genres, runtime and rating with the certification's badge, then Play, Details and "+"), and its
/// poster stands on the floor with one shelf at a time (MediaHomeViewModel), the shelves' names in a
/// line over it. Laid out and moved by Host/FloorHome, as Home is; the picture's swap waits while the
/// stick is held (ShelfSettler). Rebuilt when a background scan finishes.
/// </summary>
public sealed class MediaHomePage : MediaPage, Host.IStaysUnder, Host.IWordsByHintBar, Input.INavActionHandler
{
    private readonly MediaHomeViewModel _vm;
    private readonly TopShelf _shelf = new() { Ambient = true, Classes = { "under-places" } };
    private readonly FloorHome _floor;
    private readonly Games.HeroButtons _buttons = new();
    private readonly ContentControl _notice = new() { IsVisible = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly StatusCorner _corner;
    private readonly Host.ShelfSettler _settle = new();
    private string? _shelfArt;
    private readonly Host.StagedTiles _staged = new();
    private bool _builtOnce;

    /// <summary>The floor and its shelves, or null while a notice stands in their place (tests and screenshots).</summary>
    public FloorHome? Layout => _floor.IsVisible ? _floor : null;

    /// <summary>The buttons over the floor (tests).</summary>
    public Games.HeroButtons Buttons => _buttons;

    Rect? Host.IWordsByHintBar.WordsByHintBar => Layout?.NameBox;

    public MediaHomePage(MediaShell shell) : base(shell)
    {
        _vm = new MediaHomeViewModel(shell.Library, shell.Rules, shell.UtcNow, shell.IsRemoved);
        _settle.Instant = shell.Capture;
        _shelf.Instant = shell.Capture;
        _floor = new FloorHome(_shelf) { Instant = shell.Capture };
        _floor.CoverShown += cover => { if (ItemOf(cover) is { } item) _settle.Show(() => ShowHero(item)); };
        _buttons.Follow(this);
        // Focus comes back to the same button when the page is built again under it (KeptFocus).
        (_buttons.Main.Tag, _buttons.Details.Tag) = ("Play", "Details");
        _buttons.MorePressed += () =>
        {
            if (OptionsFor(_buttons.More) is { Choices.Count: > 0 } options) Host.Sheets.Open(_buttons.More, "Options", options.Title, options.Choices);
        };
        _corner = new StatusCorner(shell.Capture, shell.Log) { VerticalAlignment = VerticalAlignment.Top };
        var margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0);
        // No tab opens a Plex server's own page: the corner stands there alone.
        Control top = shell.Remote ? _corner : new TabBarRow(Tabs = PageParts.TopTabs(ShellRoutes.Media), _corner) { Ink = true };
        top.Margin = margin;
        Canvas.Children.AddRange([_floor, _notice, top]);
        Design.Controls.Frost.SetSource(Canvas, _shelf.Frost);
        Shell.Scan.Finished += OnScanFinished;
    }

    public override Avalonia.Input.InputElement? Top => _floor.IsVisible && _buttons.Main.IsEffectivelyVisible ? _buttons.Main : base.Top;

    /// <summary>Up between the covers and the buttons over them, on every shelf (FloorHome).</summary>
    public bool HandleAction(Input.NavAction action) => _floor.IsVisible && _floor.HandleAction(action);

    public override void Arrive() => Design.CouchMotion.Arrive(_floor);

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
    /// identify, the profile: MediaChanges), what was removed from Continue (on Home too) and the scan's state.
    /// </summary>
    protected override object? BuildStamp() => (Shell.Changes.Version, Shell.Scan.HasFolders || Shell.Remote ? (bool?)null : Shell.FoldersWaiting(), Shell.Scan.Status, Plex.PlexRow.Stamp(), Shell.Removals?.Invoke().All);

    /// <summary>The top tabs, or null on a Plex server's own page (tests).</summary>
    public CouchTabBar? Tabs { get; }

    protected override void Build()
    {
        // The first build comes as the page is first shown: the covers past the screen's edge a frame
        // later (ShellStageRowTiles).
        bool stage = !_builtOnce && !Shell.Capture;
        _builtOnce = true;
        _staged.Clear();
        _vm.Load(Shell.Scan.HasFolders, Shell.Scan.Status is ScanStatus.Running or ScanStatus.NotStarted,
            failed: !Shell.Remote && Shell.Scan.Status == ScanStatus.Failed, foldersWaiting: !Shell.Scan.HasFolders && !Shell.Remote && Shell.FoldersWaiting());

        // A Plex server's own words for an empty page (Pages/Plex), else the media folders'.
        var empty = Shell.EmptyStates?.Invoke(_vm.State) ?? _vm.Empty;
        // The Plex servers this account is on, when their films and shows are not in Watch itself: with
        // PlexInWatch off, or while the first list is still being read (never on a server's own page).
        var plex = Shell.Remote || (Shell.Remotes is not null && _vm.State == MediaHomeState.Ready) ? [] : Plex.PlexRow.Tiles();
        bool looking = _vm.State == MediaHomeState.Scanning;
        bool notice = !looking && _vm.State != MediaHomeState.Ready && plex.Count == 0;
        _notice.Content = notice ? EmptyNotice(empty!) : null;
        _notice.IsVisible = notice;
        _floor.IsVisible = !notice;
        if (looking || notice)
        {
            // The first look through the media folders: placeholder posters where the shelf will
            // be, no spinner, under words that say what is happening.
            _hero = null;
            _settle.Cancel();
            _shelf.Title = empty!.Title;
            _shelf.Details = looking ? empty.Text : null;
            _shelf.Rating = null;
            _shelf.Content = null;
            ShowLogo(null);
            ShowArt(null);
            _floor.SetRows(looking ? [("Recently added", Host.EmptyStateView.FloorPlaceholders(T.Floor.Home))] : [], null);
            return;
        }

        var sections = _vm.State == MediaHomeState.Ready ? [.. _vm.Sections] : new System.Collections.Generic.List<MediaSection>();
        if (plex.Count > 0) sections.Add(new MediaSection(Plex.PlexRow.Title, SectionLook.Wide, plex));
        // What the page showed stays, on the buttons too (a scan ending under them changed what A
        // would play), while it is still there; else the first of all.
        var tiles = sections.SelectMany(s => s.Tiles).ToList();
        var hero = (_hero is { } was ? tiles.FirstOrDefault(t => t.Kind == was.Kind && t.Id == was.Id) : null) ?? sections[0].Tiles[0];
        _floor.SetRows(sections.Select(s => (s.Title, (System.Collections.Generic.IReadOnlyList<Control>)[.. s.Tiles.Select(FloorTile)])), (hero.Kind, hero.Id));
        if (stage)
            for (int i = 0; i < _floor.RowBlocks.Count; i++) _staged.Hide(_floor.RowBlocks[i].Row, T.Floor.Home.Width, i == 0 ? 0 : Host.StagedTiles.RowsOnScreen);
        // On the buttons of a lower shelf, they act for the cover that stands risen there.
        if (_floor.BelowTop && ItemOf(_floor.CurrentCover) is { } risen) hero = risen;
        ShowHero(hero);
    }

    /// <summary>
    /// The buttons, pointed at what the page shows, as on Home and in Games: a film's Play or Resume,
    /// a show's Up next, an episode's Play, then Details (an episode's is its show's page) and "+".
    /// </summary>
    private void PointButtons(MediaTileItem item)
    {
        MediaAction? play = null;
        MediaTarget? page = null;
        switch (item.Kind)
        {
            case MediaTileKind.Film:
                var film = new FilmDetailsViewModel(Shell.Library, item.Id, Shell.Rules);
                film.Load();
                play = film.PageActions.FirstOrDefault(a => a.Target is Play);
                page = new OpenFilm(item.Id);
                break;
            case MediaTileKind.Show:
                var show = new ShowViewModel(Shell.Library, item.Id, Shell.Rules);
                show.Load();
                play = show.UpNext;
                page = new OpenShow(item.Id);
                break;
            case MediaTileKind.Episode when item.Target is Play { Request: var request }:
                play = new(MediaText.PlayLabel(request), "IconPlay", true, item.Target);
                page = item.Carries?.Details;
                break;
            case MediaTileKind.Plex:
                play = new(item.Target is OpenPlex { MachineId: null } ? "Sign in" : "Open", "IconChevron", true, item.Target);
                break;
        }
        System.Action? details = page is { } to ? () => Go(to) : null;
        bool more = OffersOptions(item.Kind);
        if (play is { } main) _buttons.Set(main.Label, HintFor(main.Target), () => Go(main.Target), details, more, icon: main.Icon);
        else _buttons.Set("Details", "Details", details, null, more);
        if (!ReferenceEquals(_shelf.Content, _buttons.View)) _shelf.Content = _buttons.View;
    }

    /// <summary>X on the buttons, and "+", act for what the page shows.</summary>
    public override (string Title, System.Collections.Generic.IReadOnlyList<MenuChoice> Choices)? OptionsFor(Avalonia.Input.InputElement focused) =>
        _shelf.IsVisualAncestorOf(focused) ? _hero is { } hero ? OptionsFor(hero) : null : base.OptionsFor(focused);

    public override bool HasOptions(Avalonia.Input.InputElement focused) =>
        (_shelf.IsVisualAncestorOf(focused) ? _hero : ItemOf(focused)) is { } item && OffersOptions(item.Kind);

    /// <summary>The shelf's swaps (tests).</summary>
    public Host.ShelfSettler Settle => _settle;

    private string? _shelfLogo;

    /// <summary>The title's logo in place of its typed name (visual upgrade 3); no words while it is
    /// on its way (TopShelf.AwaitLogo).</summary>
    private void ShowLogo(string? logo)
    {
        if (logo == _shelfLogo) return;
        _shelfLogo = logo;
        _shelf.Logo = null;
        if (logo is null) return;
        Shell.Artwork.Now(logo, (int)T.Floor.WatchLogoWidth, _shelf.AwaitLogo());
    }

    /// <summary>What the shelf shows, and its buttons act on.</summary>
    private MediaTileItem? _hero;

    private void ShowHero(MediaTileItem item)
    {
        _hero = item;
        // A film's own "-trailer" file plays behind the shelf once focus rests.
        if (Host.ShelfPreviews.Current is { } previews)
            previews.For(_shelf).Focus(item.Kind == MediaTileKind.Film && Shell.Library.Film(item.Id) is { } film
                ? Host.ShelfPreviews.Film(film.Id, film.Files.Select(f => f.Path).ToList()) : null);
        _shelf.Details = item.HeroDetails;
        _shelf.Title = item.Title;
        _shelf.Rating = item.HeroRating;
        PointButtons(item);
        ShowLogo(item.HeroLogo);
        ShowArt(item.Backdrop);
    }

    private void ShowArt(string? art)
    {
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

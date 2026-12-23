using System;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Gallery;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// The base of the films and shows pages: a 1920 x 1080 design canvas scaled to the screen,
/// focused controls scrolled into view (with room for the lift), the page rebuilt when it is
/// shown again (progress changes after playback) with focus put back on the same item.
/// </summary>
public abstract class MediaPage : UserControl, Host.IOptionsSource, Host.IInkFoot, Host.IKeepsPlace
{
    private object? _focusKey;

    /// <summary>The Tag of the last control here that had the cursor.</summary>
    protected object? LastFocused => _focusKey;

    /// <summary>The next build starts at the top, not where the cursor was.</summary>
    protected void ForgetPlace() => _focusKey = null;

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, MediaTileItem> _items = new();
    private bool _shownOnce;

    protected MediaPage(MediaShell shell)
    {
        Shell = shell;
        Canvas = new Panel { Width = T.ReferenceWidth, Height = T.ReferenceHeight, ClipToBounds = true, Background = G.Brush("BgBase") };
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = Canvas };
        AddHandler(GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble);
        ScrollViewer.SetBringIntoViewOnFocusChange(this, false);
    }

    public MediaShell Shell { get; }

    protected Panel Canvas { get; }

    /// <summary>Where Down from Watch's line of places comes to: the page's own first line (the sort, Play); its start when it has none.</summary>
    public virtual InputElement? Top => Host.FocusController.StartOf(this);

    /// <summary>Shown in another page's place (Watch's line): what is its own fades up; the tabs and the time, the same on both, stand still.</summary>
    public virtual void Arrive() { }

    /// <summary>Builds (or rebuilds) the page from its view model.</summary>
    protected abstract void Build();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_shownOnce) { _shownOnce = true; BuildStamped(); return; }
        RebuildIfChanged();
    }

    /// <summary>
    /// Shown again (back from a film's page, a tab switch): when nothing it shows changed, the page as
    /// built is still right. Building it again held the interface thread 66 to 160 ms at 500 films.
    /// </summary>
    protected void RebuildIfChanged()
    {
        if (BuildStamp() is { } stamp && Equals(stamp, _builtStamp)) return;
        Rebuild();
    }

    private object? _builtStamp;

    /// <summary>
    /// What the page's content depends on, compared when it is shown again: equal to the stamp
    /// of its last build, it is not built again. Null (the default): always built again.
    /// </summary>
    protected virtual object? BuildStamp() => null;

    private void BuildStamped()
    {
        _builtStamp = BuildStamp();
        Build();
    }

    /// <summary>
    /// Builds again, then puts focus back on the control showing the same item (its Tag); when that
    /// one is gone (watched, with Unwatched on), on the next one, so several can be marked in a row.
    /// </summary>
    protected void Rebuild()
    {
        var kept = Host.KeptFocus.At(this, _focusKey);
        _toGiveBack = kept;
        BuildStamped();
        if (Shell.Capture && kept is null) return;
        // After the frame's own focus restore (Loaded), which cannot find the old control any more.
        Dispatcher.UIThread.Post(() => Host.KeptFocus.WhenInFront(this, () =>
        {
            if (ReferenceEquals(_toGiveBack, kept)) _toGiveBack = null;
            if (TopLevel.GetTopLevel(this) is null || ElsewhereInFront() || kept?.Back(this) == true) return;
            // Nothing had the cursor yet (the first look through the folders): the page's start.
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null) Host.FocusController.FocusInitial(this, null);
        }), DispatcherPriority.Background);
    }

    private Host.KeptFocus? _toGiveBack;

    /// <summary>Asked by the frame as it shows the page: the new controls are laid out for it at once.</summary>
    public bool TakeFocusBack()
    {
        if (_toGiveBack is not { } kept || ElsewhereInFront()) return false;
        UpdateLayout();
        return kept.Back(this) || InsteadOfGone?.Focus(NavigationMethod.Directional) == true;
    }

    /// <summary>Where the cursor goes when what it was on is gone from a list made again under another page (its old order was not on show to read).</summary>
    protected virtual Control? InsteadOfGone => null;

    /// <summary>The cursor is on what stands around this page (Watch's line of places): it stays there.</summary>
    private bool ElsewhereInFront() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual now && !this.IsVisualAncestorOf(now)
        && this.FindAncestorOfType<WatchPage>() is { } watch && watch.IsVisualAncestorOf(now);

    /// <summary>
    /// For the hint bar on every focus move: the same answer as <see cref="OptionsFor"/> without
    /// building the choices, which read the film's details, versions and pins from media.db on the
    /// interface thread. A page that has its own OptionsFor is asked it.
    /// </summary>
    public virtual bool HasOptions(InputElement focused)
    {
        if (OwnOptions.GetOrAdd(GetType(), t => t.GetMethod(nameof(OptionsFor), [typeof(InputElement)])?.DeclaringType != typeof(MediaPage)))
            return OptionsFor(focused) is not null;
        return ItemOf(focused) is { } item && OffersOptions(item.Kind);
    }

    /// <summary>Per page type: whether it has an OptionsFor of its own.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<System.Type, bool> OwnOptions = new();

    /// <summary>
    /// X on a film: Play (or Resume and Play from start), Details, Mark as watched or unwatched;
    /// on a show: Open; on an episode in Continue watching: Resume, Play from start, Go to show, Mark
    /// as watched. The same choices as the film's own page. Whatever is in Continue watching also has
    /// Remove from Continue.
    /// </summary>
    public virtual (string Title, System.Collections.Generic.IReadOnlyList<Design.Controls.MenuChoice> Choices)? OptionsFor(InputElement focused)
    {
        return ItemOf(focused) is { } item ? OptionsFor(item) : null;
    }

    /// <summary>The same for an item, whatever has focus (Watch's "+" acts for the risen cover).</summary>
    protected (string Title, System.Collections.Generic.IReadOnlyList<Design.Controls.MenuChoice> Choices)? OptionsFor(MediaTileItem item)
    {
        var list = new System.Collections.Generic.List<Design.Controls.MenuChoice>();
        switch (item.Kind)
        {
            case MediaTileKind.Film:
                var film = new FilmDetailsViewModel(Shell.Library, item.Id, Shell.Rules);
                film.Load();
                foreach (var a in film.Actions) list.Add(new(a.Label, a.Icon, () => Go(a.Target)));
                // Details after the play choices, then Choose version (several versions), before Mark as watched.
                int at = film.Actions.Count(a => a.Target is Play);
                list.Insert(at, new("Details", "IconInfo", () => Go(new OpenFilm(item.Id))));
                if (film.Film is { HasVersions: true } several) list.Insert(at + 1, ChooseVersion(several));
                // Beside Details: a long list's end goes behind More (Sheets.MaxRows).
                if (RemoveChoice(item) is { } removeFilm) list.Insert(at + 1, removeFilm);
                if (PictureAndSound(film.Film is { } f ? WatchRows.ProfileKey(f) : Couch.Core.Profiles.TitleKeys.Film(item.Id), item.Title) is { } filmPicture) list.Add(filmPicture);
                list.AddRange(IdentifyChoices(Couch.Media.Metadata.IdentifyKind.Film, item.Id));
                break;
            case MediaTileKind.Show:
                list.Add(new("Open", "IconChevron", () => Go(new OpenShow(item.Id))));
                if (PictureAndSound(Couch.Core.Profiles.TitleKeys.Show(item.Id), item.Title) is { } showPicture) list.Add(showPicture);
                list.AddRange(IdentifyChoices(Couch.Media.Metadata.IdentifyKind.Show, item.Id));
                break;
            case MediaTileKind.Episode:
                // A started episode resumes, as a started film's X says (MediaText.PlayLabel).
                list.Add(new(item.Target is Play ep ? MediaText.PlayLabel(ep.Request) : "Play", "IconPlay", () => Go(item.Target)));
                if (item.Carries is { } carries)
                {
                    if (carries.FromStart is { } start) list.Add(new("Play from start", "IconRestart", () => Go(start)));
                    list.Add(new(ContinueTile.DetailsLabel(carries.About.Kind), "IconInfo", () => Go(carries.Details)));
                    list.Add(new("Mark as watched", "IconCheck", () => Go(carries.MarkWatched)));
                }
                if (RemoveChoice(item) is { } removeEpisode) list.Add(removeEpisode);
                break;
            default:
                return null;
        }
        return (item.Title, list);
    }

    /// <summary>"Remove from Continue", as on Home, for what is in Continue watching; null elsewhere.</summary>
    private Design.Controls.MenuChoice? RemoveChoice(MediaTileItem item) =>
        item.Carries is { } c && Shell.Removals is not null
            ? new(Home.HomePage.RemoveFromContinue, "IconClose", () => { Shell.RemoveFromContinue(c.About); Rebuild(); })
            : null;

    /// <summary>"Picture and sound" for a film or show, or null when the shell offers none (captures,
    /// tests).</summary>
    protected Design.Controls.MenuChoice? PictureAndSound(string key, string title) =>
        // A Plex title's id lasts only while the shell runs: nothing to keep a profile under.
        Shell.TitleProfiles is { } titles && !key.Contains(":-", StringComparison.Ordinal) ? Profiles.PictureAndSoundSheet.Choice(this, titles, key, title) : null;

    /// <summary>
    /// "Choose version", with the number of versions beside it: opens
    /// a sheet of the versions (<see cref="FilmDetailsViewModel.VersionChoices"/>); choosing one plays it.
    /// </summary>
    protected Design.Controls.MenuChoice ChooseVersion(FilmItem film) =>
        new(FilmDetailsViewModel.ChooseVersionLabel, "IconFilm", () => Dispatcher.UIThread.Post(() =>
        {
            var rows = FilmDetailsViewModel.VersionChoices(film, Shell.Rules)
                .Select(v => new Design.Controls.MenuChoice(v.Title, v.Current ? "IconCheck" : "IconBlank", () => Go(v.Target), v.Value)).ToList();
            Host.Sheets.Open(this, FilmDetailsViewModel.ChooseVersionLabel, film.Title, rows);
        }), $"{film.Versions.Count} versions");

    public const string IdentifyLabel = "Identify…";

    /// <summary>
    /// P4: "Identify…" (the Identify page) and, once identified by hand, "Undo identify", which
    /// goes back to matching by name at once. At the end of a film's or show's X options.
    /// </summary>
    protected System.Collections.Generic.IEnumerable<Design.Controls.MenuChoice> IdentifyChoices(Couch.Media.Metadata.IdentifyKind kind, long id)
    {
        // A Plex server's titles are identified on the server.
        if (Shell.Remote || id < 0) yield break;
        yield return new(IdentifyLabel, "IconSearch", () => Shell.Navigate(new IdentifyPage(Shell, kind, id)));
        bool identified = kind == Couch.Media.Metadata.IdentifyKind.Film ? Shell.Library.Film(id)?.Identified == true : Shell.Library.Show(id)?.Identified == true;
        if (identified)
            yield return new(IdentifyViewModel.UndoLabel, "IconRestart", () => _ = UndoIdentify(kind, id));
    }

    private async System.Threading.Tasks.Task UndoIdentify(Couch.Media.Metadata.IdentifyKind kind, long id)
    {
        var vm = new IdentifyViewModel(Shell.Library, Shell.Identify, kind, id);
        await vm.UndoAsync().ConfigureAwait(true);
        Shell.Changes.Changed("identify undone");
        Host.Sheets.FrameOf(this)?.ShowToast("Back to automatic matching", Design.Controls.ToastKind.Success);
        Rebuild();
    }

    /// <summary>Activating something: open a page or start playing.</summary>
    protected void Go(MediaTarget target)
    {
        Shell.Log.Information("{Line:l}", $"media: {target}");
        if (target is SetWatched w)
        {
            Shell.Library.SetWatched(w.FileIds, w.Watched);
            Rebuild();
            return;
        }
        if (target is SetOnWatchlist l)
        {
            Shell.Library.SetOnWatchlist(l.Kind, l.Id, l.On);
            Host.Sheets.FrameOf(this)?.ShowToast(l.On ? "Added to your watchlist" : "Taken off your watchlist", Design.Controls.ToastKind.Success);
            Rebuild();
            return;
        }
        MediaNavigation.Go(Shell, target);
    }

    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Control c) return;
        if (c.Tag is { } key) _focusKey = key;
        OnFocused(c);
        // Each scroller around it glides so it sits in a comfortable place (Host/FocusScroller).
        Host.FocusScroller.ScrollTo(c);
    }

    /// <summary>
    /// The title as its logo once decoded (visual upgrade 3), in the typed name's place and box,
    /// as the Apple TV app's product page; the typed name shows when there is none. While the logo
    /// is on its way the name keeps its place unseen (LogoWait: it flashed first).
    /// </summary>
    protected void TitleLogo(TextBlock title, string? logo, double maxWidth, double maxHeight)
    {
        if (logo is null || title.Parent is not Panel parent) return;
        var image = new Image
        {
            Stretch = Avalonia.Media.Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            MaxWidth = maxWidth, MaxHeight = maxHeight, IsVisible = false,
        };
        parent.Children.Insert(parent.Children.IndexOf(title), image);
        title.Opacity = 0;
        Shell.Artwork.Now(logo, (int)maxWidth, new LogoWait().Start(img =>
        {
            image.Source = Design.LogoTrim.Of(img);
            image.IsVisible = true;
            title.IsVisible = false;
        }, () => title.Opacity = 1));
    }

    /// <summary>The item a tile stands for, or null.</summary>
    protected MediaTileItem? ItemOf(InputElement? tile) => tile is Control c && _items.TryGetValue(c, out var item) ? item : null;

    /// <summary>What X offers on this kind of tile at all (<see cref="HasOptions"/>).</summary>
    protected static bool OffersOptions(MediaTileKind kind) => kind is MediaTileKind.Film or MediaTileKind.Show or MediaTileKind.Episode;

    /// <summary>A sort or filter chip on a grid's toolbar: a pick-one chip opens a sheet, a switch
    /// flips.</summary>
    protected static CouchChip Chip(string text, bool selected, string hint, Action press)
    {
        var chip = new CouchChip { Content = text, IsSelected = selected };
        Host.HintText.SetActivate(chip, hint);
        chip.Click += (_, _) => press();
        return chip;
    }

    /// <summary>A control on the page got focus (pages update their hero).</summary>
    protected virtual void OnFocused(Control focused) { }

    // ---- building blocks, all from the design system ----

    /// <summary>A full-bleed backdrop that cross-fades (PageChange motion) when its art changes,
    /// under the top shelf's scrims.</summary>
    protected sealed class Backdrop : Panel
    {
        private readonly Image _a = Art(), _b = Art();
        private bool _front;
        private string? _source;

        public Backdrop()
        {
            IsHitTestVisible = false;
            Children.Add(_a);
            Children.Add(_b);
            Children.Add(new Border { Background = G.Brush("TopShelfSideScrim") });
            Children.Add(new Border { Background = G.Brush("TopShelfScrim") });
        }

        private static Image Art() => Couch.Shell.Design.PagePicture.Smooth(new()
        {
            Stretch = Stretch.UniformToFill,
            Opacity = 0,
            Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.ArtworkChangeTime, Easing = CouchMotion.ArtworkChangeEasing }],
        });

        public void Show(ArtworkLoader art, string? source)
        {
            if (source == _source) return;
            _source = source;
            var (incoming, outgoing) = _front ? (_a, _b) : (_b, _a);
            _front = !_front;
            outgoing.Opacity = 0;
            if (source is null) return;
            art.Now(source, T.ReferenceWidth, img =>
            {
                if (_source != source) return;
                incoming.Source = img;
                incoming.Opacity = img is null ? 0 : 1;
            });
        }
    }

    protected static ScrollViewer Scroller(Control content, bool horizontal) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden,
    };

    /// <param name="shelf">A poster in a row of Watch: the small cover, with no name typed over its art.</param>
    protected CouchMediaTile Tile(MediaTileItem item, bool wide, bool feature = false, bool shelf = false)
    {
        var tile = new CouchMediaTile
        {
            Title = item.Title,
            Subtitle = item.Subtitle,
            Progress = item.Progress,
            IsWatched = item.IsWatched,
            Tag = (item.Kind, item.Id),
        };
        if (wide) tile.Classes.Add("wide");
        if (feature) tile.Classes.Add("feature");
        if (shelf) tile.Classes.Add("shelf");
        // Words where no poster can carry the name. One still being read shows none: they would flash.
        if (shelf && string.IsNullOrWhiteSpace(item.Art)) tile.Classes.Add("words");
        // The A hint says what A does on this tile.
        Host.HintText.SetActivate(tile, HintFor(item.Target));
        // Decoded at the size it is shown: a feature card's art at its own width, never a wide tile's
        // stretched.
        Shell.Artwork.Lazy(tile, item.Art, feature ? T.Size.TileFeatureWidth : wide ? T.Size.TileWideWidth : shelf ? T.Size.TileShelfWidth : T.Size.TileWidth, img =>
        {
            tile.Source = img;
            if (shelf) tile.Classes.Set("words", img is null); // it could not be read
        });
        tile.Click += (_, _) => Go(item.Target);
        SetOpens(tile, item);
        _items.AddOrUpdate(tile, item);
        return tile;
    }

    /// <summary>A cover on Watch's floor: the 2:3 poster, no words over it, the same as a film's on Home.</summary>
    protected CouchMediaTile FloorTile(MediaTileItem item)
    {
        var tile = new CouchMediaTile();
        StandFor(tile, item);
        Shell.Artwork.Lazy(tile, item.Poster ?? item.Art, T.Floor.Home.FocusWidth, img => tile.Source = img);
        tile.Click += (_, _) => Go(item.Target);
        return tile;
    }

    /// <summary>All a floor's cover says about its item but the picture, whatever it stood for before; null: nothing.</summary>
    protected void StandFor(CouchMediaTile tile, MediaTileItem? item)
    {
        tile.Title = item?.Title;
        tile.Subtitle = item?.Subtitle;
        tile.Progress = item?.Progress;
        tile.IsWatched = item?.IsWatched == true;
        tile.Tag = item is null ? null : (item.Kind, item.Id);
        tile.Classes.Set("progress", item?.Progress is not null); // how far it got stays on the poster
        Host.HintText.SetActivate(tile, item is null ? null : HintFor(item.Target));
        SetOpens(tile, item);
        if (item is null) _items.Remove(tile);
        else _items.AddOrUpdate(tile, item);
    }

    /// <summary>The cover's page may be made while the cursor rests on it (not a Plex server's own pages: another library).</summary>
    private void SetOpens(CouchMediaTile tile, MediaTileItem? item) =>
        Host.ReadyPage.SetOpens(tile, Shell.Remote ? null : MediaNavigation.MadeAhead(item?.Target));

    /// <summary>
    /// One word per kind of target everywhere, on tiles and buttons alike: a film or show opens its
    /// page (Details), anything that plays says Play, a Plex server opens.
    /// </summary>
    public static string HintFor(object? target) => target switch
    {
        Play => "Play",
        OpenFilm or OpenShow => "Details",
        _ => "Open",
    };

    /// <summary>The cursor stays on a button that turns into its opposite (Add to watchlist, Remove from watchlist).</summary>
    private static string TagFor(string label, object? target) => target is SetWatched or SetOnWatchlist ? target.GetType().Name : label;

    protected static CouchButton Button(string icon, string label, bool primary, Action click, object? target = null)
    {
        var b = new CouchButton { Content = G.IconAndText(icon, label), Tag = TagFor(label, target) };
        // The A hint names what A does, as on a tile ("Play", not "Select"), when the target is known.
        // Only for a target that plays or opens a page: "Mark as unwatched" or "Add to watchlist"
        // said "Open" (HintFor's word for the rest) and keep the bar's own word instead.
        if (target is Play or OpenFilm or OpenShow) Host.HintText.SetActivate(b, HintFor(target));
        if (primary) b.Classes.Add("primary");
        b.Click += (_, _) => click();
        return b;
    }

    protected static void SetText(TextBlock t, string? text)
    {
        t.Text = text;
        t.IsVisible = !string.IsNullOrEmpty(text);
    }

    /// <summary>The shared empty/busy/stopped notice (Host/EmptyState), its action wired to this
    /// shell.</summary>
    protected CouchNotice EmptyNotice(Host.EmptyState state) => Host.EmptyStateView.Build(state, action =>
    {
        switch (action)
        {
            case Host.EmptyAction.Back: Shell.GoBack(); break;
            case Host.EmptyAction.OpenSettings: Shell.OpenSettings(); break;
            case Host.EmptyAction.TryAgain: Shell.Scan.Start(); Rebuild(); break; // the page is built again when it ends
        }
    });
}

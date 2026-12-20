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
public abstract class MediaPage : UserControl, Host.IOptionsSource, Host.IInkFoot
{
    private object? _focusKey;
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
        BuildStamped();
        if (Shell.Capture && kept is null) return;
        // After the frame's own focus restore (Loaded), which cannot find the old control any more.
        Dispatcher.UIThread.Post(() => Host.KeptFocus.WhenInFront(this, () =>
        {
            if (TopLevel.GetTopLevel(this) is null || kept?.Back(this) == true) return;
            // Nothing had the cursor yet (the first look through the folders): the page's start.
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null) Host.FocusController.FocusInitial(this, null);
        }), DispatcherPriority.Background);
    }

    /// <summary>
    /// For the hint bar on every focus move: the same answer as <see cref="OptionsFor"/> without
    /// building the choices, which read the film's details, versions and pins from media.db on the
    /// interface thread. A page that has its own OptionsFor is asked it.
    /// </summary>
    public virtual bool HasOptions(InputElement focused)
    {
        if (OwnOptions.GetOrAdd(GetType(), t => t.GetMethod(nameof(OptionsFor), [typeof(InputElement)])?.DeclaringType != typeof(MediaPage)))
            return OptionsFor(focused) is not null;
        return focused is Control c && _items.TryGetValue(c, out var item) && item.Kind is MediaTileKind.Film or MediaTileKind.Show or MediaTileKind.Episode;
    }

    /// <summary>Per page type: whether it has an OptionsFor of its own.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<System.Type, bool> OwnOptions = new();

    /// <summary>
    /// X on a film: Play (or Resume and Play from start), Details, Mark as watched or unwatched;
    /// on a show: Open; on an episode tile: Play. The same choices as the film's own page.
    /// </summary>
    public virtual (string Title, System.Collections.Generic.IReadOnlyList<Design.Controls.MenuChoice> Choices)? OptionsFor(InputElement focused)
    {
        if (focused is not Control c || !_items.TryGetValue(c, out var item)) return null;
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
                break;
            default:
                return null;
        }
        return (item.Title, list);
    }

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
    /// The one meta line: the certification's badge (RatingBadge, outlined, never focusable) and
    /// the details beside it. Without a rating it is the details alone.
    /// </summary>
    protected static Control MetaLine(TextBlock details, string? rating, System.Collections.Generic.IReadOnlyList<string>? quality = null)
    {
        // The quality badges (visual upgrade 6: "4K", "Dolby Vision", "Dolby Atmos") then the
        // certification, each the same thin outline, then the year and the rest.
        var badges = (quality ?? []).Concat(string.IsNullOrEmpty(rating) ? [] : [rating]).ToList();
        if (badges.Count == 0) return details;
        var line = new DockPanel { LastChildFill = true };
        foreach (var text in badges)
        {
            var badge = new RatingBadge { Text = text, Margin = Host.ScreenCanvas.Resource<Thickness>("InsetRatingBadge"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(badge, Dock.Left);
            line.Children.Add(badge);
        }
        details.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(details);
        return line;
    }

    /// <summary>
    /// The title as its logo once decoded (visual upgrade 3), in the typed name's place and box,
    /// as the Apple TV app's product page; the typed name shows when there is none. While the logo
    /// is on its way the name keeps its place unseen (LogoWait: it flashed first).
    /// </summary>
    protected void TitleLogo(TextBlock title, string? logo, double maxHeight = T.Size.ShelfLogoHeight)
    {
        if (logo is null || title.Parent is not Panel parent) return;
        var image = new Image
        {
            Stretch = Avalonia.Media.Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = T.Size.ShelfLogoWidth, MaxHeight = maxHeight, IsVisible = false,
        };
        parent.Children.Insert(parent.Children.IndexOf(title), image);
        title.Opacity = 0;
        Shell.Artwork.Now(logo, T.Size.ShelfLogoWidth, new LogoWait().Start(img =>
        {
            image.Source = Design.LogoTrim.Of(img);
            image.IsVisible = true;
            title.IsVisible = false;
        }, () => title.Opacity = 1));
    }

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
        _items.AddOrUpdate(tile, item);
        return tile;
    }

    /// <summary>
    /// One word per kind of target everywhere, on tiles and buttons alike: a film or show opens its
    /// page (Details), anything that plays says Play, an "All …" tile opens the grid.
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
        // said "Open" (HintFor's word for an "All …" tile) and keep the bar's own word instead.
        if (target is Play or OpenFilm or OpenShow) Host.HintText.SetActivate(b, HintFor(target));
        if (primary) b.Classes.Add("primary");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>
    /// Hero text: the big title, then the meta line under it, then
    /// up to <paramref name="lines"/> lines of overview.
    /// </summary>
    protected static (StackPanel Panel, TextBlock Details, TextBlock Title, TextBlock Overview) HeroText(int lines)
    {
        // One meta line, as everywhere (TV-DESIGN-STANDARDS "Hero"): cut with an ellipsis, never a
        // second line.
        var details = G.Text("", "body secondary");
        details.TextWrapping = TextWrapping.NoWrap;
        details.TextTrimming = TextTrimming.CharacterEllipsis;
        // The name on up to two lines, never ending on a lone ellipsis (CouchTitleText).
        var title = new Design.Controls.CouchTitleText { TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.WordEllipsis };
        title.Classes.Add("headline");
        var overview = G.Text("", "body secondary");
        overview.MaxLines = lines;
        overview.TextTrimming = TextTrimming.WordEllipsis;
        var panel = new StackPanel
        {
            Spacing = T.Space.S,
            MaxWidth = T.Size.TopShelfTextWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { title, details, overview },
        };
        return (panel, details, title, overview);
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

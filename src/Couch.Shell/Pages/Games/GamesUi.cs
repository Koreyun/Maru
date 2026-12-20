using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Couch.Core.Ipc;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>Everything the home and games pages need, so they can be built with or without a shell
/// host (screenshots).</summary>
public sealed class GamesContext
{
    public required GameLibraryState Library { get; init; }

    /// <summary>Your completion status and rating per game (library.db's game_marks in the shell;
    /// memory elsewhere).</summary>
    public GameMarksState Marks { get; init; } = GameMarksState.InMemory();

    /// <summary>Null when games cannot be played from here (screenshots).</summary>
    public GamePlayController? Play { get; init; }

    /// <summary>The profile in use: Home's Continue row and Kids Home follow it. Null: Everyone.</summary>
    public Func<Couch.Core.Profiles.ProfileScope>? Profile { get; init; }

    /// <summary>A game's own picture and sound: X offers "Picture and sound". Null: not offered.</summary>
    public Pages.Profiles.TitleProfilesShell? TitleProfiles { get; init; }

    /// <summary>Save backups through Ludusavi: X offers them. Null: not offered.</summary>
    public GameSaves? Saves { get; init; }

    public ArtworkImages Images { get; init; } = new();

    /// <summary>
    /// Cover art for the games grid: loaded only near the screen and let go far from it, in a
    /// cache bounded by memory (the films grid's loader), so a library of thousands stays light.
    /// </summary>
    public Media.ArtworkLoader Covers { get; init; } = new(Serilog.Core.Logger.None);
    public Action<string, object?> Navigate { get; init; } = (_, _) => { };
    public Func<bool> GoBack { get; init; } = () => false;
    public Func<IpcMessage, Task<bool>> SendToAgent { get; init; } = _ => Task.FromResult(false);
    public ILogger Log { get; init; } = Serilog.Core.Logger.None;

    /// <summary>The films for the home screen's Films row (null: no media library, the row is left
    /// out).</summary>
    public Func<Pages.Home.IHomeFilms?> Films { get; init; } = () => null;

    /// <summary>
    /// Told when the films and shows library changed (a play state saved, a watched mark, a scan
    /// finished, the library opened): Home builds its film rows again. The
    /// shell's is <see cref="Media.MediaChanges.Shared"/>.
    /// </summary>
    public Media.MediaChanges FilmChanges { get; init; } = new();

    /// <summary>"Remove from Continue" on Home (library.db's side table in the shell; memory
    /// elsewhere).</summary>
    public Pages.Home.ContinueRemovals Continue { get; init; } = Pages.Home.ContinueRemovals.InMemory();

    /// <summary>The web apps on Home's Apps row (the shell's Pages/Apps/WebAppsShell; none in
    /// screenshots and most tests).</summary>
    public Func<System.Collections.Generic.IReadOnlyList<Couch.Core.WebApps.WebApp>> Apps { get; init; } = () => [];

    /// <summary>Opens a web app through the Play controller (WebAppsShell.Open).</summary>
    public Action<Couch.Core.WebApps.WebApp> OpenApp { get; init; } = _ => { };

    /// <summary>
    /// What Steam is doing: the Games space's Downloads and Not
    /// installed rows and the update badge. Null: none of them (most tests, older pictures).
    /// </summary>
    public SteamActivityState? Steam { get; init; }

    /// <summary>Home's "Out this week" row from the Steam wishlist (none in screenshots and most
    /// tests).</summary>
    public Pages.Home.HomeWishlist Wishlist { get; init; } = Pages.Home.HomeWishlist.None();

    /// <summary>Rendering offscreen for screenshots: no focus moves, no timers.</summary>
    public bool Capture { get; init; }

    /// <summary>Where the games grid remembers its sort and filter (the shell's views.json; in memory
    /// for screenshots and tests).</summary>
    public Couch.Core.Browse.ViewMemory Views { get; init; } = Couch.Core.Browse.ViewMemory.InMemory();
}

/// <summary>Small builders so the pages read like their layout. Every value comes from the design
/// system.</summary>
internal static class Ui
{
    public static TextBlock Text(string? text, string classes = "body")
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) t.Classes.Add(c);
        return t;
    }

    /// <summary>
    /// The one page header: the page's name in Title and, under it, one line in Body, secondary
    /// (a count, a version, what the page is for). Every page with a header uses this, at the
    /// safe area's top-left corner, so titles sit in the same place on every screen.
    /// </summary>
    public static StackPanel PageHeader(string title, string? subtitle) => PageParts.PageHeader(title, subtitle is null ? null : PageParts.Subtitle(subtitle));

    /// <summary>The page header with a subtitle the page keeps updating (the games count).</summary>
    public static StackPanel PageHeader(string title, TextBlock? subtitle) => PageParts.PageHeader(title, subtitle);

    /// <summary>A small field label over a value ("Play time" over "8 hours"): Caption, tertiary,
    /// sentence case.</summary>
    public static TextBlock Label(string text) => PageParts.FieldLabel(text);

    public static Geometry Icon(string key) => ScreenCanvas.Resource<Geometry>(key);

    /// <summary>Button content: an icon and a word.</summary>
    public static StackPanel IconAndText(string icon, string text) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = T.Space.S,
        Children =
        {
            new PathIcon { Data = Icon(icon), Width = T.Size.IconSize * 0.75, Height = T.Size.IconSize * 0.75 },
            new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
        },
    };

    public static CouchButton Button(object content, Action click, bool primary = false)
    {
        var b = new CouchButton { Content = content };
        if (primary) b.Classes.Add("primary");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A 2:3 cover tile for the games grid: its art loads only once it comes near the
    /// screen.</summary>
    public static CouchTile LazyCoverTile(Game game, GamesContext ctx, string? subtitle = null)
    {
        // A store cover carries the name in its art: the typed one comes up only on focus.
        var tile = new CouchTile { Title = game.Name, Subtitle = subtitle, Tag = game.Id, Classes = { "poster" } };
        HintText.SetActivate(tile, "Details");
        ctx.Covers.Lazy(tile, GameArt.Cover(game), T.Size.TileWidth, img => tile.Source = img);
        return tile;
    }

    /// <summary>The game's logo over its wide tile's clean art, when it has both
    /// (GameArt.WideLogo).</summary>
    public static void LoadLogo(CouchTile tile, Game game, GamesContext ctx)
    {
        if (GameArt.WideLogo(game) is { } logo)
            ctx.Images.LoadInto(logo, T.Size.TileWideWidth * T.Size.TileLogoWidthShare, bmp => tile.Logo = bmp);
    }

    /// <summary>A 16:9 tile for a game.</summary>
    public static CouchTile WideTile(Game game, GamesContext ctx, string? subtitle = null)
    {
        // An update waiting in Steam: the same tile with the media tile's badge (IconDownload).
        CouchTile tile = ctx.Steam?.UpdatePending(game) == true
            ? new CouchMediaTile { Title = game.Name, Subtitle = subtitle, Tag = game.Id, IsUpdatePending = true }
            : new CouchTile { Title = game.Name, Subtitle = subtitle, Tag = game.Id };
        tile.Classes.Add("wide");
        ctx.Images.LoadInto(GameArt.Wide(game), T.Size.TileWideWidth, bmp => tile.Source = bmp);
        LoadLogo(tile, game, ctx);
        GamePrefetch.Attach(tile, game, ctx); // focus resting on it reads its page's online parts ahead
        return tile;
    }

    /// <summary>A game's cover for a floor (FloorShelf): its 2:3 art, its name said under the floor.</summary>
    public static CouchTile FloorCover(Game game, GamesContext ctx, T.Floor.Stand stand)
    {
        // An update waiting in Steam: the same cover with the media tile's badge (IconDownload).
        CouchTile tile = ctx.Steam?.UpdatePending(game) == true
            ? new CouchMediaTile { Title = game.Name, Tag = game.Id, IsUpdatePending = true }
            : new CouchTile { Title = game.Name, Tag = game.Id };
        ctx.Images.LoadInto(GameArt.Cover(game), stand.FocusWidth, bmp => tile.Source = bmp);
        GamePrefetch.Attach(tile, game, ctx); // focus resting on it reads its page's online parts ahead
        return tile;
    }

    /// <summary>The last cover of a shelf that leads on to the rest.</summary>
    public static CouchTile FloorSeeAll(string note, Action open)
    {
        var all = new CouchTile { Title = "See all", Subtitle = note, Icon = Icon("IconLibrary"), Classes = { "action" } };
        HintText.SetActivate(all, "Open");
        all.Click += (_, _) => open();
        return all;
    }

    /// <summary>
    /// Scrolls whatever gets focus to a comfortable place with a smooth glide (Host/FocusScroller),
    /// so moving along a row or down the page keeps the cursor in one place while the page moves.
    /// </summary>
    public static void KeepFocusInView(Control page) => FocusScroller.Attach(page);

    /// <summary>
    /// The page's tiles in focus order, by their tag (game id), with the panel each sits in (a
    /// row, or the grid): taken before a rebuild, so <see cref="FocusGameOrNeighbour"/> can find
    /// where a tile that went was.
    /// </summary>
    public static System.Collections.Generic.IReadOnlyList<(string Tag, int Group)> TileOrder(Control page)
    {
        var list = new System.Collections.Generic.List<(string, int)>();
        var groups = new System.Collections.Generic.List<Visual?>();
        foreach (var c in FocusController.Candidates(page))
        {
            if (c is not Control { Tag: string tag } control) continue;
            var parent = Avalonia.VisualTree.VisualExtensions.GetVisualParent(control);
            if (parent is FloorSlot slot) parent = Avalonia.VisualTree.VisualExtensions.GetVisualParent(slot);
            int group = groups.IndexOf(parent);
            if (group < 0) { groups.Add(parent); group = groups.Count - 1; }
            list.Add((tag, group));
        }
        return list;
    }

    /// <summary>
    /// Focus back on the game with this id; when its tile is gone (a game uninstalled while its
    /// tile was focused), on its neighbour as it stood in <paramref name="before"/>: the next one
    /// in the same row or grid, else the one before it, else the nearest still there.
    /// </summary>
    public static bool FocusGameOrNeighbour(Control page, string? id, System.Collections.Generic.IReadOnlyList<(string Tag, int Group)> before)
    {
        if (id is null) return false;
        var now = new System.Collections.Generic.Dictionary<string, Control>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in FocusController.Candidates(page))
            if (c is Control { Tag: string tag } control) now.TryAdd(tag, control);
        if (now.TryGetValue(id, out var same)) return same.Focus(NavigationMethod.Directional);
        int at = -1;
        for (int i = 0; i < before.Count && at < 0; i++)
            if (string.Equals(before[i].Tag, id, StringComparison.OrdinalIgnoreCase)) at = i;
        if (at < 0) return false;
        int group = before[at].Group;
        bool Try(int i, bool sameGroup) => i >= 0 && i < before.Count && (!sameGroup || before[i].Group == group)
            && now.TryGetValue(before[i].Tag, out var c) && c.Focus(NavigationMethod.Directional);
        // The same row first: the next tile, then the one before; then the nearest anywhere.
        foreach (bool sameGroup in new[] { true, false })
            for (int d = 1; d < before.Count; d++)
                if (Try(at + d, sameGroup) || Try(at - d, sameGroup)) return true;
        return false;
    }

    /// <summary>
    /// The cover a page of shelves had focus on before a rebuild: its shelf by name, its place there,
    /// and its tag (or, for See all and Surprise me, its title). <c>Live</c>: focus was on it then;
    /// else it is the one last left (the page was away). Null when focus was on something else.
    /// </summary>
    public static ShelfPlace? PlaceOf(Control page, System.Collections.Generic.IReadOnlyList<FloorShelf> rows, int lastRow)
    {
        var focused = FocusController.Focused(page) as Visual;
        int row = lastRow;
        if (focused is not null)
        {
            row = -1;
            for (int i = 0; i < rows.Count && row < 0; i++) if (Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(rows[i], focused)) row = i;
        }
        if (row < 0 || row >= rows.Count || rows[row].CurrentCover is not { } cover) return null;
        return new(rows[row].Title, rows[row].Current, cover.Tag as string, (cover as CouchTile)?.Title, Live: focused is not null);
    }

    /// <summary>
    /// Focus back on that cover in its own shelf: a game stands in several at once (Continue playing,
    /// Installed, its store), and by its id alone focus jumped to the first of them. Gone from the
    /// shelf while focus was on it: the next one there. False: the shelf or the cover went.
    /// </summary>
    public static bool FocusPlace(System.Collections.Generic.IReadOnlyList<FloorShelf> rows, ShelfPlace place)
    {
        // A collection may have the name of a row of Maru's own: the one with the cover in it.
        var named = rows.Where(r => r.Title == place.Row).ToList();
        foreach (var shelf in named)
            foreach (var cover in shelf.Covers)
                if (place.Tag is { } tag ? cover.Tag is string t && string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)
                    : cover.Tag is null && (cover as CouchTile)?.Title == place.Title) return cover.Focus(NavigationMethod.Directional);
        if (!place.Live || named.FirstOrDefault() is not { Covers: { Count: > 0 } covers }) return false;
        int at = Math.Min(place.Index, covers.Count - 1);
        if (covers[at].Tag is null && at > 0) at--; // a game before See all
        return covers[at].Focus(NavigationMethod.Directional);
    }

    /// <summary>Puts focus on the control tagged with this game id, if there is one on the page.</summary>
    public static bool FocusGame(Control page, string? id)
    {
        if (id is null) return false;
        foreach (var c in FocusController.Candidates(page))
        {
            if (c is Control { Tag: string tag } control && string.Equals(tag, id, StringComparison.OrdinalIgnoreCase))
                return control.Focus(NavigationMethod.Directional);
        }
        return false;
    }

    /// <summary>
    /// Shows a game's shelf art: the file path first (the blur cache's key), then the picture
    /// once decoded, or none if it cannot be read. <paramref name="stillWanted"/> drops a late
    /// result after focus has moved on.
    /// </summary>
    public static void LoadShelf(TopShelf shelf, string? art, GamesContext ctx, Func<bool> stillWanted)
    {
        void Show(Avalonia.Media.Imaging.Bitmap? bmp)
        {
            if (!stillWanted()) return;
            shelf.ArtworkPath = art;
            shelf.Source = bmp;
        }
        var task = ctx.Images.Load(art, T.ReferenceWidth);
        if (task.IsCompleted) { Show(task.IsCompletedSuccessfully ? task.Result : null); return; }
        var ui = Dispatcher.UIThread; // read on the interface thread, not the decoder's (ArtworkLoader.Now)
        task.ContinueWith(t => ui.Post(() => Show(t.IsCompletedSuccessfully ? t.Result : null)), TaskScheduler.Default);
    }

    /// <summary>A scroller that never shows a bar: focus does the scrolling.</summary>
    public static ScrollViewer Scroller(Control content, bool horizontal) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = horizontal ? Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = horizontal ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
    };
}

/// <summary>Where focus stood on a page of shelves (<see cref="Ui.PlaceOf"/>).</summary>
internal sealed record ShelfPlace(string Row, int Index, string? Tag, string? Title, bool Live);

/// <summary>A page's toast: one at a time, bottom centre inside the safe area, gone after
/// ToastHold.</summary>
internal sealed class PageToast
{
    private readonly DispatcherTimer _timer = new() { Interval = T.Motion.ToastHold };

    public PageToast()
    {
        View = new CouchToast
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = ScreenCanvas.Resource<Thickness>("SafeMargin"),
        };
        _timer.Tick += (_, _) => { _timer.Stop(); View.IsOpen = false; };
    }

    public CouchToast View { get; }

    public void Show(string text, ToastKind kind = ToastKind.Info)
    {
        View.Kind = kind;
        View.Content = text;
        View.IsOpen = true;
        _timer.Stop();
        _timer.Start();
    }
}

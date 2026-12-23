using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// Pieces every page shares, so the same thing looks the same on every screen: the page header
/// and the tile grid. Built only from the design system's tokens and type classes.
/// </summary>
public static class PageParts
{
    /// <summary>
    /// At Larger text two columns of sections stand one above the other, each section's rows as
    /// their own items in the page's list: side by side, a column taller than what is left of the
    /// page was hidden whole by the list's edge rule (ScrollEdgeFade.HideCut) and half the page
    /// stood empty. Pages with two columns ask this.
    /// </summary>
    public static bool StackColumns => Couch.Shell.Design.ShellAccessibility.Current.TextSize == Couch.Core.Design.TextSize.Larger;

    /// <summary>
    /// The one page header: the page's name in Title and, under it, one line in Body, secondary
    /// (a count, a version, what the page is for). Placed at the safe area's top-left corner by
    /// the page, so titles sit in the same place on every screen.
    /// </summary>
    public static StackPanel PageHeader(string title, TextBlock? subtitle)
    {
        var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        heading.Classes.Add("title");
        var header = new StackPanel { Spacing = T.Space.Xs, Children = { heading } };
        if (subtitle is not null) header.Children.Add(subtitle);
        return header;
    }

    /// <summary>
    /// The name of a page of floors (Games, all games, films and shows), its count on the same
    /// baseline: at Floor.GamesTitleY on the safe edge.
    /// </summary>
    public static StackPanel FloorTitle(TextBlock title, TextBlock count)
    {
        title.TextWrapping = count.TextWrapping = TextWrapping.NoWrap;
        title.Classes.Add("headline");
        title.FontWeight = (FontWeight)(int)T.Weight.Bold;
        count.Classes.AddRange(["body", "tertiary", "numeric"]);
        count.VerticalAlignment = VerticalAlignment.Bottom;
        count.Margin = new Avalonia.Thickness(0, 0, 0, (T.Type.Headline.LineHeight - T.Type.Headline.Size) / 2);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = T.Space.L,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Avalonia.Thickness(T.SafeArea.Horizontal, T.Floor.GamesTitleY, 0, 0),
            Children = { title, count },
        };
    }

    /// <summary>A header's subtitle line: Body, secondary, wrapping.</summary>
    public static TextBlock Subtitle(string? text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        t.Classes.Add("body");
        t.Classes.Add("secondary");
        return t;
    }

    /// <summary>
    /// The title over a row of tiles ("Continue playing"): Subtitle, secondary, in sentence case
    /// like every other sentence on screen. Every row on every page (home, films and shows,
    /// search) uses it.
    /// </summary>
    public static TextBlock RowTitle(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        t.Classes.Add("subtitle");
        t.Classes.Add("secondary");
        return t;
    }

    /// <summary>
    /// A small label over a value ("Play time" over "8 hours", a game's facts): Caption, tertiary,
    /// sentence case. Quiet, so the value carries the line.
    /// </summary>
    public static TextBlock FieldLabel(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        t.Classes.Add("caption");
        t.Classes.Add("tertiary");
        return t;
    }

    /// <summary>
    /// A fact on the floor or under it: its label over its value, in a column of Floor.FactWidth, so
    /// every page's facts start at the same places. <paramref name="style"/>: the value's type class.
    /// </summary>
    public static StackPanel Fact(string label, string value, string style, out TextBlock said)
    {
        said = new TextBlock
        {
            Text = value, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.WordEllipsis,
            Margin = new Avalonia.Thickness(0, 0, T.Space.M, 0), // room before the next column
        };
        said.Classes.AddRange([style, "numeric"]);
        return new StackPanel { Width = T.Floor.FactWidth, Spacing = T.Space.Xxs, Children = { FieldLabel(label), said } };
    }

    /// <summary>
    /// A list or grid that scrolls under something fixed (a header, a group's help) fades out over
    /// its top <c>ScrollFade</c> pixels instead of ending on a hard line. The lists keep at least
    /// that much room above their first row, so nothing at rest is faded.
    /// </summary>
    public static void FadeTopEdge(Control scroller) => scroller.OpacityMask = ScreenCanvas.Resource<IBrush>("ScrollTopFade");

    /// <summary>
    /// A row of tiles running to the screen's left edge hides what has scrolled past its first
    /// column.
    /// </summary>
    public static void FadeLeadingEdge(Control rowScroller) => rowScroller.OpacityMask = ScreenCanvas.Resource<IBrush>("RowLeadFade");

    /// <summary>
    /// The grid of cover tiles (all games, all films, all shows): the same gaps everywhere, room
    /// between rows for the lift and its shadow.
    /// </summary>
    public static WrapPanel TileGrid() => new()
    {
        Orientation = Orientation.Horizontal,
        ItemSpacing = T.Size.TileGap,
        LineSpacing = T.Size.TileRowGap,
    };

    /// <summary>
    /// A grid's header with two toolbars: a button row (in the button slot, as the one-toolbar
    /// header) and a row of chips under it (Edit game: Rename and Reset, then Cover, Background,
    /// Logo). Each stays on one line and scrolls sideways at bigger text, as <see cref="Toolbar"/>.
    /// </summary>
    public static StackPanel GridHeader(Control header, Control buttons, Control chips)
    {
        var panel = GridHeader(header, buttons);
        panel.Children.Add(Toolbar(chips));
        return panel;
    }

    /// <summary>
    /// The header of every grid page (games, films, shows): the page header, then a toolbar slot
    /// one button high (empty where a grid has no options), so the first row of covers sits at
    /// the same height on all three. Place it at the safe area's top-left corner.
    /// </summary>
    public static StackPanel GridHeader(Control header, Control? toolbar)
    {
        var slot = new Panel { Height = T.Size.ButtonHeight };
        if (toolbar is not null) slot.Children.Add(Toolbar(toolbar));
        return new StackPanel
        {
            Spacing = T.Space.L,
            Margin = new Avalonia.Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0),
            Children = { header, slot },
        };
    }

    /// <summary>
    /// A row of buttons or chips that must stay on one line (a grid's toolbar, a header's actions):
    /// when bigger text (Text size) makes it wider than its room, it scrolls sideways with focus
    /// instead of running past the safe area or onto a second line. At the standard size it fits
    /// and nothing changes.
    /// </summary>
    public static ScrollViewer Toolbar(Control row)
    {
        // A page that rebuilds its header passes the same row again: take it out of the old bar first.
        if (row.Parent is Border { Parent: ContentControl oldBar } oldRoom) { oldRoom.Child = null; oldBar.Content = null; }
        else if (row.Parent is ContentControl old) old.Content = null;
        // The scroller clips, and a focused button or chip grows past its own edges: cut to the
        // unlifted size, its rounded corners came out square ("Your 2026" on Play stats, overnight
        // sweep 2026-12-14). Room for the lift on every side, given back by the margin, so the
        // row stays where it was.
        return new ScrollViewer
        {
            Content = new Border { Padding = new Avalonia.Thickness(ToolbarLiftRoom, T.Focus.GlowRoomTop, ToolbarLiftRoom, T.Focus.GlowRoomBottom), Child = row },
            Margin = new Avalonia.Thickness(-ToolbarLiftRoom, -T.Focus.GlowRoomTop, -ToolbarLiftRoom, -T.Focus.GlowRoomBottom),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            HorizontalAlignment = row.HorizontalAlignment,
            VerticalAlignment = row.VerticalAlignment,
        };
    }

    /// <summary>
    /// A row of chips from screen edge to screen edge (Search's filters, its recent searches): the
    /// first one on the safe margin, and room above and below for the focused one's whole glow,
    /// given back by the margin so the row takes only <paramref name="gap"/> over its chips (the
    /// glow was cut along the top and the bottom, seen on a TV 2026-12-15).
    /// </summary>
    public static ScrollViewer ChipRow(Control row, double gap) => new()
    {
        Content = new Border { Padding = new Avalonia.Thickness(T.SafeArea.Horizontal, T.Focus.GlowRoomTop, T.SafeArea.Horizontal, T.Focus.GlowRoomBottom), Child = row },
        Margin = new Avalonia.Thickness(-T.SafeArea.Horizontal, gap - T.Focus.GlowRoomTop, -T.SafeArea.Horizontal, gap - T.Focus.GlowRoomBottom),
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };

    /// <summary>Room a toolbar keeps beside its row for the focused control's lift (Focus.Scale on a wide button).</summary>
    public const double ToolbarLiftRoom = T.Space.L;

    /// <summary>Between a grid's header and its first row: the grid's own row gap (room for the lift).</summary>
    public static Avalonia.Thickness GridMargin => new(T.SafeArea.Horizontal, T.Size.TileRowGap, T.SafeArea.Horizontal, T.Size.HintBarFade);

    /// <summary>
    /// A page's vertical scroller ends at the hint bar's band, never under it, and fades out over
    /// HintBarFade above it (and over ScrollFade at its top, under a fixed header): what scrolls off
    /// softens away instead of being sliced by the bar or the header. Its content keeps HintBarFade
    /// of room at the end (GridMargin), so the last row comes to rest clear of the fade.
    /// </summary>
    public static void ScrollAboveHints(ScrollViewer scroller, bool fadeTop = true)
    {
        EndAboveHints(scroller);
        void Update()
        {
            if (scroller.Bounds.Height > 0) scroller.OpacityMask = Design.FadeMasks.Vertical(scroller.Bounds.Height, fadeTop ? T.Size.ScrollFade : 0, T.Size.HintBarFade);
        }
        scroller.SizeChanged += (_, _) => Update();
        Update();
    }

    /// <summary>
    /// A grid of covers (games, films, shows) under its header, above the hint bar: it ends at the
    /// bar's band as <see cref="ScrollAboveHints"/> and scrolls by whole rows (tvOS;
    /// FocusScroller.RowSnap, Core ScrollRule.GridRows), so the top row in view always sits
    /// TileRowGap under the chips: never cut, never after a row-sized gap (release candidate
    /// check, 1). The room under the last row (ScrollRule.GridFoot, at least HintBarFade) lets it
    /// stop on whole rows to its end. The top fades only while a glide passes a row under it
    /// (Design.ScrollEdgeFade.AttachGrid); the foot keeps the hint bar's fade.
    /// </summary>
    public static void GridAboveHints(ScrollViewer scroller)
    {
        EndAboveHints(scroller);
        FocusScroller.SetRowSnap(scroller, true);
        void Foot()
        {
            if (scroller.Content is not Control grid) return;
            double pitch = FocusScroller.RowPitch(scroller), viewport = scroller.Viewport.Height;
            if (pitch <= 0 || viewport <= 0) return;
            double foot = Core.Design.ScrollRule.GridFoot(viewport, grid.Margin.Top + grid.Bounds.Height, pitch, T.Size.HintBarFade);
            if (System.Math.Abs(grid.Margin.Bottom - foot) > 0.5) grid.Margin = new Avalonia.Thickness(grid.Margin.Left, grid.Margin.Top, grid.Margin.Right, foot);
        }
        scroller.SizeChanged += (_, _) => Foot();
        scroller.LayoutUpdated += (_, _) => Foot();
        Design.ScrollEdgeFade.AttachGrid(scroller);
    }

    private static void EndAboveHints(ScrollViewer scroller) =>
        scroller.Margin = new Avalonia.Thickness(scroller.Margin.Left, scroller.Margin.Top, scroller.Margin.Right, T.Size.HintBarReserve);

    /// <summary>Sizes a cover for a grid (GridTileWidth x GridTileHeight): six columns fill the safe width.</summary>
    public static TTile GridTile<TTile>(TTile tile) where TTile : Control
    {
        tile.Width = T.Size.GridTileWidth;
        tile.Height = T.Size.GridTileHeight;
        return tile;
    }

    /// <summary>The top tabs' names as LB and RB step through them (ShellRoutes.Tabs); a Kids
    /// profile has no Settings and no Music tab.</summary>
    public static System.Collections.Generic.IReadOnlyList<string> TabNames() =>
        [.. System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(ShellRoutes.Tabs,
            r => ShellHost.Current?.IsHidden(r) != true), ShellRoutes.DisplayName)];

    /// <summary>
    /// LB, the tabs, RB for the space a tab opens (<paramref name="route"/>, one of ShellRoutes.Tabs),
    /// that space's name marked: every space LB and RB reach shows where they lead, not Home alone.
    /// With a shelf (Home, Games, Watch), the tabs fade away while focus is down in the rows, as
    /// the shelf turns compact.
    /// </summary>
    public static Design.Controls.CouchTabBar TopTabs(string route, Design.Controls.TopShelf? shelf = null)
    {
        var names = TabNames();
        int current = System.Math.Max(0, System.Linq.Enumerable.ToList(names).IndexOf(ShellRoutes.DisplayName(route)));
        var tabs = new Design.Controls.CouchTabBar(names, current) { Follow = () => TabNames() };
        if (shelf is not null)
        {
            // The shelf's words stay under the tabs: their height (the wood mark hangs below the
            // names) and a gap.
            double scale = Design.ShellAccessibility.Current.TextScale;
            shelf.TopRoom = T.Type.Body.LineHeight * scale + T.Space.Xs + T.Size.TabMarkHeight + T.Space.L;
            tabs.Shown = !shelf.Compact && !shelf.Crowded;
            shelf.PropertyChanged += (_, e) =>
            {
                if (e.Property == Design.Controls.TopShelf.CompactProperty || e.Property == Design.Controls.TopShelf.CrowdedProperty)
                    tabs.Shown = !shelf.Compact && !shelf.Crowded;
            };
        }
        return tabs;
    }

    /// <summary>A row of tiles (home, films and shows, search): same-size tiles, <c>TileGap</c> apart.</summary>
    public static StackPanel TileRow() => new() { Orientation = Orientation.Horizontal, Spacing = T.Size.TileGap };
}

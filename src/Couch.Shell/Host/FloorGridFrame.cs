using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// The page of every game, film or show: the tabs and the
/// time, the page's name with its count (or the line of places that says it), one line of chips, and under them the covers on their floors
/// (<see cref="FloorGrid"/>). Everything over the covers stands where it does on the Games page, so
/// See all changes the covers and nothing else.
/// </summary>
public sealed class FloorGridFrame : Panel
{
    /// <summary>Where the covers scroll away: the chips' foot.</summary>
    private const double GridTop = T.Floor.GamesChipsY + T.Floor.GamesChipHeight;

    private readonly Panel _body = new() { Margin = new Thickness(0, GridTop, 0, 0) };
    private readonly ScrollViewer _chips;

    /// <param name="space">The tab the page belongs to (ShellRoutes.Tabs).</param>
    /// <param name="chips">The sort and the filters.</param>
    /// <param name="action">A button across from the name, or null.</param>
    /// <param name="named">False where a line of places already says the page's name (Watch).</param>
    /// <param name="tabs">False where no tab opens the page (a Plex server's own): the corner stands there alone.</param>
    public FloorGridFrame(string space, StatusCorner corner, Control chips, Control? action = null, bool named = true, bool tabs = true)
    {
        Tabs = PageParts.TopTabs(space);
        Corner = corner;
        _chips = PageParts.ChipRow(chips, 0);
        _chips.VerticalAlignment = VerticalAlignment.Top;
        _chips.Margin = new Thickness(0, T.Floor.GamesChipsY - T.Focus.GlowRoomTop, 0, 0);
        Children.Add(_body);
        Children.Add(_chips);
        if (named) Children.Add(PageParts.FloorTitle(Title, Count));
        if (action is not null)
        {
            action.HorizontalAlignment = HorizontalAlignment.Right;
            action.VerticalAlignment = VerticalAlignment.Top;
            action.Margin = new Thickness(0, T.Floor.GamesTitleY, T.SafeArea.Horizontal, 0);
            Children.Add(action);
        }
        Control top = tabs ? new TabBarRow(Tabs, corner) : corner;
        if (!tabs) top.VerticalAlignment = VerticalAlignment.Top;
        top.Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0);
        Children.Add(top);
    }

    /// <summary>The chips and the covers fade up: another place's stood here (Watch's line).</summary>
    public void Arrive()
    {
        Design.CouchMotion.Arrive(_chips);
        Design.CouchMotion.Arrive(_body);
    }

    public CouchTabBar Tabs { get; }
    public StatusCorner Corner { get; }
    public TextBlock Title { get; } = new();
    public TextBlock Count { get; } = new();

    /// <summary>The covers under the chips: they scroll by whole floors, so the one with focus is always the first.</summary>
    public static ScrollViewer Scroller(FloorGrid grid)
    {
        grid.Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.GamesLineY - T.Floor.Grid.Height - GridTop, T.SafeArea.Horizontal, T.Size.HintBarFade);
        var scroller = new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        PageParts.GridAboveHints(scroller);
        return scroller;
    }

    /// <summary>What stands under the chips: the covers' scroller, or the notice in their place.</summary>
    public void Show(params Control[] body)
    {
        _body.Children.Clear();
        _body.Children.AddRange(body);
    }
}

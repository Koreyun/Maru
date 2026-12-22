using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Couch.Shell.Controls.Keyboard;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// The search pages: the tabs and the time, the
/// keyboard, and beside it what is typed in large letters on a line of wood with the filters under
/// it. What was found stands on the floor below, where Home's covers stand, its count on the line of
/// Home's shelf names.
/// </summary>
public sealed class SearchFrame : Panel
{
    private readonly OnScreenKeyboard _keyboard;
    private readonly WrapPanel _filters;

    /// <param name="space">The tab the page belongs to (ShellRoutes.Tabs).</param>
    /// <param name="filters">The filter chips; they wrap beside the keyboard.</param>
    /// <param name="found">What was found: a shelf on the floor.</param>
    /// <param name="instead">What may stand in its place, on the safe edge under the count.</param>
    public SearchFrame(string space, StatusCorner corner, OnScreenKeyboard keyboard, CouchTextField field, WrapPanel filters, TextBlock count, Control found, params Control[] instead)
    {
        _keyboard = keyboard;
        _filters = filters;
        Tabs = PageParts.TopTabs(space);
        keyboard.HorizontalAlignment = HorizontalAlignment.Left;
        keyboard.VerticalAlignment = VerticalAlignment.Top;
        keyboard.Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.SearchKeysY, 0, 0);
        field.Classes.Add("typed");
        filters.ItemSpacing = filters.LineSpacing = T.Floor.GamesChipGap;
        filters.Margin = new Thickness(0, T.Space.Xl, 0, 0);
        var beside = new StackPanel
        {
            Margin = new Thickness(T.SafeArea.Horizontal + OnScreenKeyboard.DesignWidth + T.Floor.SearchBeside, T.Floor.SearchKeysY, T.SafeArea.Horizontal, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Children = { field, Line(), filters },
        };
        count.Classes.Add("shelf-name");
        count.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        count.VerticalAlignment = VerticalAlignment.Top;
        count.HorizontalAlignment = HorizontalAlignment.Left;
        count.Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.HomeNamesY, 0, 0);
        // The floor is always there, also with nothing on it.
        Children.Add(new FloorLine { Margin = new Thickness(0, T.Floor.HomeLineY, 0, 0) });
        Children.Add(found);
        double under = T.Floor.HomeNamesY + T.Type.Caption.LineHeight * Design.ShellAccessibility.Current.TextScale;
        foreach (var c in instead)
        {
            c.VerticalAlignment = VerticalAlignment.Top;
            c.Margin = new Thickness(c.Margin.Left, under + c.Margin.Top, 0, 0);
            Children.Add(c);
        }
        Children.Add(count);
        Children.Add(beside);
        Children.Add(keyboard);
        Children.Add(new TabBarRow(Tabs, corner) { Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0) });
    }

    /// <summary>The top tabs (tests).</summary>
    public CouchTabBar Tabs { get; }

    /// <summary>
    /// Right from a key on the keyboard's right edge goes to the filter level with it. The keyboard's
    /// rows wrap around, so on its own it would never let focus out sideways.
    /// </summary>
    public bool LeaveKeyboardRight()
    {
        if (!_keyboard.HasFocus || FocusController.Focused(this) is not Control key) return false;
        if (key.TranslatePoint(new Point(key.Bounds.Width, key.Bounds.Height / 2), this) is not { } at
            || _keyboard.TranslatePoint(new Point(_keyboard.Bounds.Width, 0), this) is not { } edge || at.X < edge.X - T.Size.KeyGap) return false;
        var chip = _filters.Children.OfType<CouchChip>().Where(c => c.IsEffectivelyVisible && c.IsEffectivelyEnabled)
            .OrderBy(c => System.Math.Round(System.Math.Abs(c.TranslatePoint(new Point(0, c.Bounds.Height / 2), this)!.Value.Y - at.Y)))
            .ThenBy(c => c.Bounds.X).FirstOrDefault();
        return chip?.Focus(NavigationMethod.Directional) == true;
    }

    private static Border Line()
    {
        var line = new Border { Height = T.Floor.WoodLineHeight, IsHitTestVisible = false };
        line.Bind(Border.BackgroundProperty, line.GetResourceObservable("WoodBrush"));
        return line;
    }
}

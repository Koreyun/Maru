using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// The top tabs, shown at the top left of every space LB and RB reach: the tab names in a line. The tab you are on is white and SemiBold,
/// with a short bar of Maru's wood under it; the others are secondary. Transparent over the
/// art (the shelf's side scrim is strongest there), never focusable: LB and RB move between the
/// tabs, as they always have (ShellController.SwitchTab). The page fades it away while focus is
/// down in the rows (<see cref="Shown"/>), as the shelf turns compact.
/// </summary>
public sealed class CouchTabBar : UserControl
{
    /// <summary>Marks the bar (tests and screenshots find it by this).</summary>
    public const string BarTag = "tab-bar";

    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = T.Floor.TabGap, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<TextBlock> _labels = [];
    private readonly List<Rectangle> _marks = [];

    public CouchTabBar(IReadOnlyList<string> tabs, int current)
    {
        Focusable = false;
        IsHitTestVisible = false;
        Tag = BarTag;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        ShowNames(tabs);
        Content = _row;
        Opacity = 1;
        Transitions =
        [
            new Avalonia.Animation.DoubleTransition { Property = OpacityProperty,
                Duration = CouchMotion.Reduced ? CouchMotion.ReducedFadeTime : CouchMotion.ScrollTime,
                Easing = CouchMotion.Reduced ? CouchMotion.ReducedFadeEasing : CouchMotion.ScrollEasing },
        ];
        Current = current;
    }

    private void ShowNames(IReadOnlyList<string> tabs)
    {
        Tabs = tabs;
        _labels.Clear();
        _marks.Clear();
        _row.Children.Clear();
        foreach (var name in tabs)
        {
            var label = new TextBlock { Text = name, TextWrapping = TextWrapping.NoWrap };
            label.Classes.Add("body");
            var mark = new Rectangle
            {
                Width = T.Size.TabMarkWidth,
                Height = T.Size.TabMarkHeight,
                RadiusX = T.Size.TabMarkHeight / 2,
                RadiusY = T.Size.TabMarkHeight / 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, T.Space.Xs, 0, 0),
            };
            mark.Bind(Shape.FillProperty, mark.GetResourceObservable("WoodBrush"));
            _labels.Add(label);
            _marks.Add(mark);
            _row.Children.Add(new StackPanel { Children = { label, mark }, VerticalAlignment = VerticalAlignment.Top });
        }
    }

    /// <summary>The names as they are now: asked again when a tab comes or goes (the Music tab's setting) while the bar is in the window.</summary>
    public Func<IReadOnlyList<string>>? Follow { get; init; }

    private void NameAgain()
    {
        if (Follow?.Invoke() is not { } now || now.SequenceEqual(Tabs)) return;
        string on = _current >= 0 && _current < Tabs.Count ? Tabs[_current] : "";
        ShowNames(now);
        Current = Math.Max(0, now.ToList().IndexOf(on));
    }

    /// <summary>The tab names, in order.</summary>
    public IReadOnlyList<string> Tabs { get; private set; } = [];

    private int _current = -1;

    /// <summary>The tab you are on (its name white, the wood under it).</summary>
    public int Current
    {
        get => _current;
        set
        {
            _current = value;
            for (int i = 0; i < _labels.Count; i++)
            {
                bool on = i == value;
                _labels[i].Classes.Set("secondary", !on);
                _labels[i].FontWeight = on ? (FontWeight)(int)T.Type.Subtitle.Weight : (FontWeight)(int)T.Type.Body.Weight;
                _marks[i].Opacity = on ? 1 : 0;
            }
        }
    }

    /// <summary>The name of tab <paramref name="index"/> as shown (tests).</summary>
    public string NameAt(int index) => _labels[index].Text ?? "";

    private bool _shown = true;

    /// <summary>Shown over the full shelf; faded away (and so out of the way of the compact shelf's title) once focus is in the rows.</summary>
    public bool Shown
    {
        get => _shown;
        set
        {
            if (_shown == value) return;
            _shown = value;
            // Decided as the page is first laid out (a crowded shelf, Larger text): there at once,
            // never a fade the moment the page appears.
            if (!_settled)
            {
                var transitions = Transitions;
                Transitions = null;
                Opacity = value ? 1 : 0;
                Transitions = transitions;
            }
            else Opacity = value ? 1 : 0;
        }
    }

    // Set once the page's first layout is done (after the layout and render jobs of the frame the
    // bar joined the screen in): a change before then is part of that layout.
    private bool _settled;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        NameAgain();
        Host.ShellRoutes.TabsChanged += NameAgain;
        _settled = false;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _settled = true, Avalonia.Threading.DispatcherPriority.Background);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Host.ShellRoutes.TabsChanged -= NameAgain;
        base.OnDetachedFromVisualTree(e);
    }
}

/// <summary>
/// The top of a page with the tabs: the tabs at the left, the page's corner (the pads, the clock,
/// the profile, the quiet note) at the right, both on the safe area's top line. When the two do
/// not fit side by side (Larger text with three pads and the clock), the corner steps down under
/// the tabs instead of running into them, still at the right.
/// </summary>
public sealed class TabBarRow : Panel
{
    private readonly Control _tabs, _corner;
    private readonly Border _ink = new() { IsHitTestVisible = false };

    /// <summary>
    /// The screen's top right corner goes softly to ink under the corner's small words, so they read
    /// over a white sky (Material.CornerInkReachX): for a row over a picture. The row stands on the
    /// safe area's top line.
    /// </summary>
    public bool Ink { get; set; }

    public TabBarRow(Control tabs, Control corner)
    {
        _tabs = tabs;
        _corner = corner;
        _ink.Bind(Border.BackgroundProperty, _ink.GetResourceObservable("CornerInk"));
        Children.Add(_ink);
        Children.Add(tabs);
        Children.Add(corner);
    }

    /// <summary>The corner is under the tabs, not beside them (tests).</summary>
    public bool CornerBelow { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        _tabs.Measure(availableSize);
        _corner.Measure(availableSize);
        // In a page that scrolls as one sheet (a game's own) there is no height to take all of.
        return double.IsInfinity(availableSize.Height)
            ? availableSize.WithHeight(_tabs.DesiredSize.Height + T.Space.M + _corner.DesiredSize.Height) : availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var tabs = _tabs.DesiredSize;
        var corner = _corner.DesiredSize;
        CornerBelow = tabs.Width + T.Space.Xl + corner.Width > finalSize.Width;
        _tabs.Arrange(new Rect(0, 0, tabs.Width, tabs.Height));
        double top = CornerBelow ? tabs.Height + T.Space.M : 0;
        _corner.Arrange(new Rect(finalSize.Width - corner.Width, top, corner.Width, corner.Height));
        _ink.Opacity = Ink && corner.Width > 0 && corner.Height > 0 ? 1 : 0;
        double left = finalSize.Width - corner.Width - T.Material.CornerInkReachX;
        _ink.Arrange(new Rect(left, -T.SafeArea.Vertical, finalSize.Width + T.SafeArea.Horizontal - left, T.SafeArea.Vertical + top + corner.Height + T.Material.CornerInkReachY));
        return finalSize;
    }
}

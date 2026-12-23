using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.QuickMenu;

/// <summary>
/// The quick menu's own window, separate from the shell's full-screen one so opening it over a
/// game never brings the shell's pages in front: borderless, transparent, on the main display,
/// with the dock at the foot. It is never shown, and never takes the
/// focus, until the quick menu is opened; it is on top only while open,
/// and closing hides it. QuickMenuHost decides when.
/// </summary>
public sealed class QuickMenuWindow : Window
{
    private readonly Panel _canvas = new() { Width = T.ReferenceWidth, Height = T.ReferenceHeight };

    // The game's own picture, for a game that minimised under the menu; nothing over any other.
    private readonly Image _behind = new() { Stretch = Stretch.Fill };

    /// <summary>What stands behind the menu over the whole screen; null: see-through.</summary>
    public IImage? Behind { get => _behind.Source; set => _behind.Source = value; }

    public QuickMenuWindow()
    {
        Title = Couch.Core.Brand.QuickMenuTitle;
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        CanResize = false;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Styles.Add(FocusVisual.NoFocusRings());
        Content = new Panel { Children = { _behind, new Viewbox { Stretch = Stretch.Uniform, Child = _canvas } } };
    }

    public void ShowPanel(QuickMenuPanel panel)
    {
        _canvas.Children.Clear();
        _canvas.Children.Add(panel);
    }

    /// <summary>
    /// Takes the closed menu's panel away. A hidden window keeps what it holds, so its clock went on
    /// waking the interface thread all through the game.
    /// </summary>
    public void ClearPanel() => _canvas.Children.Clear();

    /// <summary>
    /// Puts the panel in this window, which is not shown, asks for its layout and takes it away
    /// again, so the code of the window, the panel and its rows has run once before the first real
    /// open (QuickMenuHost.WarmUp). A window never shown has no visual tree yet, so the templates
    /// themselves are still made at the first open. Nothing is drawn and nothing takes the focus.
    /// </summary>
    public void Warm(QuickMenuPanel panel)
    {
        ShowPanel(panel);
        var size = new Size(T.ReferenceWidth, T.ReferenceHeight);
        _canvas.Measure(size);
        _canvas.Arrange(new Rect(size));
        _canvas.Children.Clear();
    }

    /// <summary>Covers the main display (the TV on the couch), in physical pixels.</summary>
    public void PlaceOnMainDisplay()
    {
        if (Screens.Primary is not { } main) return;
        Position = main.Bounds.Position;
        double scale = main.Scaling;
        Width = main.Bounds.Width / scale;
        Height = main.Bounds.Height / scale;
    }

    public nint Handle => TryGetPlatformHandle()?.Handle ?? 0;
}

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// The lamp on the floor under a page's buttons (a film's, a game's): it stands under the one with
/// focus, slides with it, and goes out when focus leaves them.
/// </summary>
public sealed class ButtonLamp : Panel
{
    private readonly FloorLight _light = new(T.Floor.ButtonLampWidth, T.Floor.ButtonLampHeight) { Opacity = 0 };
    private readonly Control _page;

    /// <param name="page">Where focus moves; the lamp lies in it, or in the sheet it scrolls.</param>
    /// <param name="floorY">The floor, from the top of this panel.</param>
    public ButtonLamp(Control page, double floorY)
    {
        _page = page;
        IsHitTestVisible = false;
        _light.Margin = new Thickness(-_light.Width / 2, floorY - _light.Wall, 0, 0);
        Children.Add(_light);
        page.AddHandler(GotFocusEvent, OnFocus, RoutingStrategies.Bubble);
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Light(FocusController.Focused(_page)), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The lamp is up (tests).</summary>
    public bool Lit => _light.Opacity > 0;

    private void OnFocus(object? sender, FocusChangedEventArgs e) => Light(e.Source as InputElement);

    private void Light(InputElement? focused)
    {
        if (focused is not CouchButton { Parent: StackPanel row } button || !row.Classes.Contains("hero-buttons") || !IsAttachedToVisualTree()
            || button.TranslatePoint(new Point(button.Bounds.Width / 2, 0), this) is not { } at)
        {
            CouchMotion.TakeOver(_light, FloorShelf.Fade());
            _light.Opacity = 0;
            return;
        }
        bool slides = Lit && !CouchMotion.Reduced;
        CouchMotion.TakeOver(_light, slides ? [.. FloorShelf.Slide(), .. FloorShelf.Fade()] : FloorShelf.Fade());
        _light.RenderTransform = FloorMotion.Slide(at.X);
        _light.Opacity = 1;
    }

    private bool IsAttachedToVisualTree() => TopLevel.GetTopLevel(this) is not null;
}

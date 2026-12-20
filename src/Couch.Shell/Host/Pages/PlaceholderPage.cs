using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host.Pages;

/// <summary>
/// What a route shows before its screen exists: the screen's name, one line saying it is not
/// built yet, and a Back button. Built only from the design system.
/// </summary>
public sealed class PlaceholderPage : UserControl
{
    public PlaceholderPage(string route, System.Action goBack)
    {
        Route = route;
        var back = new CouchButton { Content = "Back" };
        back.Click += (_, _) => goBack();
        var title = new TextBlock { Text = ShellRoutes.DisplayName(route) };
        title.Classes.Add("headline");
        var body = new TextBlock { Text = "This screen is not built yet.", TextWrapping = TextWrapping.Wrap };
        body.Classes.Add("body");
        body.Classes.Add("secondary");
        Content = ScreenCanvas.Wrap(new StackPanel
        {
            Margin = ScreenCanvas.Resource<Avalonia.Thickness>("SafeMargin"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Spacing = T.Space.L,
            Children = { title, body, back },
        });
    }

    public string Route { get; }
}

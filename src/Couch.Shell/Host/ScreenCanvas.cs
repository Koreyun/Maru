using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// The design canvas every page is laid out on: 1920 x 1080 design pixels on the base
/// background, scaled uniformly to the screen, so one design
/// pixel is two physical pixels on the 4K TV. Use <see cref="Wrap"/> as a page's content.
/// </summary>
public static class ScreenCanvas
{
    public static Viewbox Wrap(Control content)
    {
        var canvas = new Border
        {
            Width = T.ReferenceWidth,
            Height = T.ReferenceHeight,
            ClipToBounds = true,
            Child = content,
            Background = Resource<IBrush>("BgBase"),
        };
        return new Viewbox { Stretch = Stretch.Uniform, Child = canvas };
    }

    /// <summary>A design system resource (Design/DesignResources), from code.</summary>
    public static TValue Resource<TValue>(string key) =>
        Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var v) && v is TValue value
            ? value
            : throw new System.Collections.Generic.KeyNotFoundException("design resource " + key);
}

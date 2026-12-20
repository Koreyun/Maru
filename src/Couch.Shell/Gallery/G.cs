using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Gallery;

/// <summary>Small helpers so gallery pages read like the layouts they show. Every value comes from the design system.</summary>
internal static class G
{
    public static object Res(string key) =>
        Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) ? v! : throw new System.Collections.Generic.KeyNotFoundException(key);

    public static IBrush Brush(string key) => (IBrush)Res(key);
    public static CornerRadius Radius(string key) => (CornerRadius)Res(key);
    public static Thickness Thick(string key) => (Thickness)Res(key);
    public static Geometry Icon(string key) => (Geometry)Res(key);

    public static TextBlock Text(string text, string classes = "body")
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        foreach (var c in classes.Split(' ', System.StringSplitOptions.RemoveEmptyEntries)) t.Classes.Add(c);
        return t;
    }

    /// <summary>A section label: uppercase, as labels always are.</summary>
    public static TextBlock Label(string text) => Text(text.ToUpperInvariant(), "label tertiary");

    public static StackPanel Section(string label, Control content) => new()
    {
        Spacing = T.Space.M,
        Children = { Label(label), content },
    };

    public static StackPanel Row(double spacing, params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        p.Children.AddRange(children);
        return p;
    }

    public static StackPanel Column(double spacing, params Control[] children)
    {
        var p = new StackPanel { Spacing = spacing };
        p.Children.AddRange(children);
        return p;
    }

    public static PathIcon PathIcon(string key, string brush = "TextPrimary") => new()
    {
        Data = Icon(key),
        Width = T.Size.IconSize,
        Height = T.Size.IconSize,
        Foreground = Brush(brush),
    };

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

    public static T2 With<T2>(this T2 c, params string[] classes) where T2 : StyledElement
    {
        foreach (var k in classes) c.Classes.Add(k);
        return c;
    }

}

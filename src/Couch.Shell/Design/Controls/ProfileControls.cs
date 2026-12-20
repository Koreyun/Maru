using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Core.Design;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// A profile's picture: a circle in the avatar's colour with its
/// icon in white, and the name under it. It lifts like every focusable control (PART_Surface casts
/// the shadow, PART_Specular catches the highlight: Theme.axaml). <see cref="Note"/> is a quiet
/// line under the name ("Kids", "PIN"). Sizes from DesignTokens.Profiles.
/// </summary>
public sealed class CouchAvatar : CouchPressable
{
    public CouchAvatar(string name, string? picture, string? note = null, double size = T.Profiles.AvatarSize)
    {
        Avatar = T.Profiles.Avatar(picture);
        ProfileName = name;
        Note = note;
        Width = size + 2 * T.Space.L;
        Background = Brushes.Transparent;
        Padding = default;
        CornerRadius = new CornerRadius(size / 2);
        Template = new FuncControlTemplate<CouchAvatar>((owner, _) => Build(owner, size));
    }

    public ProfileAvatar Avatar { get; }
    public string ProfileName { get; }
    public string? Note { get; }

    private static Panel Build(CouchAvatar a, double size)
    {
        var circle = new Panel { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        var surface = new Border
        {
            Name = "PART_Surface",
            CornerRadius = new CornerRadius(size / 2),
            Background = new SolidColorBrush(Color.FromArgb(a.Avatar.Color.A, a.Avatar.Color.R, a.Avatar.Color.G, a.Avatar.Color.B)),
        };
        // The icon over the surface, a Path of its own (not the surface's child, not a PathIcon the button's styles would recolour).
        var glyph = new Avalonia.Controls.Shapes.Path
        {
            Width = size * T.Profiles.AvatarGlyph / T.Profiles.AvatarSize,
            Height = size * T.Profiles.AvatarGlyph / T.Profiles.AvatarSize,
            Fill = DesignResources.Paper,
            Stretch = Stretch.Uniform,
            Data = Host.ScreenCanvas.Resource<Geometry>(a.Avatar.Icon),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        surface.Bind(Border.BoxShadowProperty, surface.GetResourceObservable("ShadowNone"));
        var specular = new Border { Name = "PART_Specular", CornerRadius = new CornerRadius(size / 2), Opacity = 0 };
        specular.Bind(Border.BackgroundProperty, specular.GetResourceObservable("SpecularBrush"));
        circle.Children.Add(surface);
        circle.Children.Add(glyph);
        circle.Children.Add(specular);
        var name = new TextBlock { Text = a.ProfileName, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = a.Width };
        name.Classes.Add("subtitle");
        var column = new StackPanel { Spacing = T.Space.M, Children = { circle, name } };
        if (a.Note is { Length: > 0 } note)
        {
            var n = new TextBlock { Text = note, HorizontalAlignment = HorizontalAlignment.Center };
            n.Classes.Add("caption");
            n.Classes.Add("secondary");
            column.Children.Add(n);
        }
        // The root is a Panel, so CouchPressable adds the high-contrast outline over it.
        return new Panel { Children = { column } };
    }
}

/// <summary>A profile's picture without focus or name: Home's corner badge and the desk window's list.</summary>
public sealed class CouchAvatarBadge : Border
{
    public CouchAvatarBadge(string? picture, double size = T.Profiles.BadgeSize)
    {
        var a = T.Profiles.Avatar(picture);
        Width = Height = size;
        CornerRadius = new CornerRadius(size / 2);
        Background = new SolidColorBrush(Color.FromArgb(a.Color.A, a.Color.R, a.Color.G, a.Color.B));
        Child = new PathIcon
        {
            Width = size * 0.5, Height = size * 0.5, Foreground = DesignResources.Paper,
            Data = Host.ScreenCanvas.Resource<Geometry>(a.Icon),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        IsHitTestVisible = false;
    }
}

/// <summary>The PIN's four dots: filled for each digit typed, a ring for the rest.</summary>
public sealed class CouchPinDots : StackPanel
{
    private readonly Border[] _dots = new Border[Couch.Core.Profiles.PinLock.Length];

    public CouchPinDots()
    {
        Orientation = Orientation.Horizontal;
        Spacing = T.Profiles.PinDotGap;
        HorizontalAlignment = HorizontalAlignment.Center;
        for (int i = 0; i < _dots.Length; i++)
        {
            _dots[i] = new Border { Width = T.Profiles.PinDot, Height = T.Profiles.PinDot, CornerRadius = new CornerRadius(T.Profiles.PinDot / 2), BorderThickness = new Thickness(3) };
            _dots[i].Bind(Border.BorderBrushProperty, _dots[i].GetResourceObservable("TextPrimary"));
            Children.Add(_dots[i]);
        }
        Show(0);
    }

    public int Filled { get; private set; }

    public void Show(int filled)
    {
        Filled = filled;
        for (int i = 0; i < _dots.Length; i++)
        {
            if (i < filled) _dots[i].Bind(Border.BackgroundProperty, _dots[i].GetResourceObservable("TextPrimary"));
            else _dots[i].Background = Brushes.Transparent;
        }
    }
}

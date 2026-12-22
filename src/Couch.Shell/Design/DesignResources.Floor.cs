using Avalonia;
using Avalonia.Media;
using Couch.Core.Design;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design;

/// <summary>The floor, its lamp, the pills and the sill (DesignTokens.Floor) as resources, with the rest of the theme.</summary>
public sealed partial class DesignResources
{
    private void ApplyFloorSizes(AccessibilityLook look)
    {
        this["SillWidth"] = T.Floor.SillWidth;
        this["SillHeight"] = T.Floor.SillHeight;
        this["SillRadius"] = new CornerRadius(T.Floor.SillRadius);
        this["SillMargin"] = new Thickness(0, 0, 0, -(T.Floor.SillGap + T.Floor.SillHeight));
        this["FloorHeroMargin"] = new Thickness(T.SafeArea.Horizontal, T.Floor.HomeHeroY, T.SafeArea.Horizontal, 0);
        this["BannerHeroMargin"] = new Thickness(T.SafeArea.Horizontal, T.Floor.BannerHeroY, T.SafeArea.Horizontal, 0);
        this["BannerHeight"] = T.Floor.BannerHeight;
        this["BannerLogoWidth"] = T.Floor.BannerLogoWidth;
        this["BannerLogoHeight"] = T.Floor.BannerLogoHeight;
        this["HomeLogoWidth"] = T.Floor.HomeLogoWidth;
        this["HomeLogoHeight"] = T.Floor.HomeLogoHeight;
        this["HeroMetaGap"] = T.Floor.HeroMetaGap;
        this["HeroButtonsMargin"] = new Thickness(0, T.Floor.HeroButtonsGap - T.Floor.HeroMetaGap, 0, 0);
        this["ClockSize"] = T.Floor.ClockSize * ShellAccessibility.Current.TextScale;
        this["TopScrimHeight"] = T.Floor.TopScrimHeight;
        this["ViewChipHeight"] = T.Floor.GamesChipHeight;
        this["PlaceHeight"] = T.Floor.PlaceHeight;
        this["PlaceCount"] = T.Floor.PlaceCount;
        this["PaddingPlace"] = new Thickness(T.Space.Xl - T.Space.Xs, 0);
        this["WatchHeroMargin"] = new Thickness(T.SafeArea.Horizontal, T.Floor.WatchHeroY, T.SafeArea.Horizontal, 0);
        this["WatchLogoHeight"] = T.Floor.WatchLogoHeight;
        this["WatchLogoWidth"] = T.Floor.WatchLogoWidth;
        this["PaddingNameChip"] = new Thickness(T.Space.M, 0);
        this["DockTitleMaxLines"] = T.Floor.DockTitleLines;
        // The number's line is taller than the icon beside it: pulled up so the two share a middle.
        this["DockNumberMargin"] = new Thickness(0, -T.Space.S, 0, 0);
        this["PlayerCardHeight"] = T.Size.PlayerCardHeight;
        this["PlayerCardMinWidth"] = T.Size.PlayerCardMinWidth;
        this["PlayerCardMaxWidth"] = T.Size.PlayerCardMaxWidth;
        this["PaddingPlayerCard"] = new Thickness(T.Space.L, T.Space.M);
        this["PaddingDockCard"] = new Thickness(T.Space.L, T.Space.L, T.Space.S, T.Space.M);
        this["PaddingDockSlider"] = new Thickness(T.Space.L);
        this["PaddingFloorAppCaption"] = new Thickness(T.Space.S, 0, T.Space.S, T.Space.S);
        this["PaddingFloorCaption"] = new Thickness(T.Space.S, T.Space.Xl, T.Space.S, T.Space.S);
        // A risen cover is drawn at its rest size and scaled, so its corner and outline are divided
        // by the scale: on screen they are the same 10 px corner and 2 px line as everywhere.
        foreach (var (name, stand) in new[] { ("Tall", T.Floor.Home), ("Low", T.Floor.Shelf) })
        {
            double line = look.HighContrast ? 0 : T.Floor.Outline / stand.Rise;
            this["FloorRadius" + name] = new CornerRadius(T.Radius.Cover / stand.Rise);
            this["FloorOutline" + name] = new Thickness(line);
            this["FloorOutlineMargin" + name] = new Thickness(-line);
            this["FloorOutlineRadius" + name] = new CornerRadius(T.Radius.Cover / stand.Rise + line);
        }
    }

    private void ApplyFloorColors(T.ThemePalette palette)
    {
        var paper = ToColor(T.Colors.TextPrimary);
        var b = ToColor(palette.BgBase);
        var wood = ToColor(MaruLook.Wood);
        bool solid = palette.HighContrast;
        // Under the button hints: a pool of ink, or a solid plate in high contrast (CouchHintBar).
        var ink = WithAlpha(b, A(solid ? T.Accessibility.HighContrastScrim : T.Material.HintsInkDim));
        // In pixels from its top, so the words are on the even part whatever the bar's height.
        Gradient("HintsInk", new RelativePoint(0, 0, RelativeUnit.Absolute), new RelativePoint(0, T.Material.HintsInkFull, RelativeUnit.Absolute),
            (WithAlpha(ink, 0), 0), (WithAlpha(ink, (byte)(ink.A * 0.15)), 0.25), (WithAlpha(ink, (byte)(ink.A / 2)), 0.5), (WithAlpha(ink, (byte)(ink.A * 0.85)), 0.75), (ink, 1));
        Corner("CornerInk", ink, T.Material.CornerInkHold);
        Solid("HintsPlate", solid ? ToColor(palette.BgOverlay) : WithAlpha(b, 0));
        // Pills and cards at rest: paper, thin, over whatever is behind. High contrast: the solid control colour.
        Solid("PillRest", solid ? ToColor(palette.BgControl) : WithAlpha(paper, A(T.Floor.PillRest)));
        Solid("ChipRest", solid ? ToColor(palette.BgControl) : WithAlpha(paper, A(T.Floor.ChipRest)));
        Solid("RowLine", WithAlpha(paper, A(solid ? 0.5 : T.Floor.RowLine)));
        Solid("CardRest", solid ? ToColor(palette.BgControl) : WithAlpha(paper, A(T.Floor.CardRest)));
        Solid("ChosenRest", solid ? ToColor(palette.BgControl) : WithAlpha(wood, A(T.Floor.ChosenRest)));

        var left = new RelativePoint(0, 0, RelativeUnit.Relative);
        var right = new RelativePoint(1, 0, RelativeUnit.Relative);
        var foot = new RelativePoint(0, 1, RelativeUnit.Relative);
        var line = WithAlpha(wood, A(T.Floor.WoodLineOpacity));
        var none = WithAlpha(wood, 0);
        double from = T.Floor.WoodLineInset, full = from + T.Floor.WoodLineFade;
        Gradient("FloorWoodLine", left, right, (none, from), (line, full), (line, 1 - full), (none, 1 - from));

        Glow("LampPool", 0, WithAlpha(ToColor(MaruLook.Lamp), A(T.Floor.PoolOpacity)), WithAlpha(wood, A(T.Floor.PoolShoulder)));
        Glow("LampWall", 1, WithAlpha(wood, A(T.Floor.WallOpacity)), WithAlpha(wood, A(T.Floor.WallShoulder)));
        var bright = ToColor(MaruLook.LampLine);
        Gradient("LampLine", left, right, (WithAlpha(bright, 0), 0), (bright, 0.35), (bright, 0.65), (WithAlpha(bright, 0), 1));
        Glow("FloorContact", 0.5, Color.FromArgb(A(T.Floor.ContactOpacity), 0, 0, 0), Color.FromArgb(A(T.Floor.ContactOpacity * T.Floor.GlowShoulder), 0, 0, 0));
        foreach (var (name, stand) in new[] { ("Tall", T.Floor.Home), ("Low", T.Floor.Shelf) })
            this["FloorShadow" + name] = new BoxShadows(new BoxShadow
            {
                OffsetY = T.Floor.ShadowOffsetY / stand.Rise, Blur = T.Floor.ShadowBlur / stand.Rise, Color = ToColor(T.Colors.Shadow),
            });

        // A full-screen picture behind words on the left and covers at the foot (Home, a game's page).
        // High contrast holds the side scrim's strength over the whole text column.
        double reach = solid ? T.Material.ShelfTextReach : T.Floor.SideScrimMid;
        byte near = A(solid ? System.Math.Max(T.Floor.SideScrim, palette.ShelfTextDim) : T.Floor.SideScrim), mid = A(solid ? palette.ShelfTextDim : T.Floor.SideScrimMidDim);
        Gradient("FloorSideScrim", left, right, (WithAlpha(b, near), 0), (WithAlpha(b, mid), reach), (WithAlpha(b, A(T.Floor.SideScrimAfter)), System.Math.Max(T.Floor.SideScrimEnd, reach + 0.2)), (WithAlpha(b, A(T.Floor.SideScrimFar)), 1));
        Gradient("FloorFootScrim", foot, left, (b, 0), (b, T.Floor.FootScrimFull), (WithAlpha(b, A(T.Floor.FootScrimMidDim)), T.Floor.FootScrimMid), (WithAlpha(b, 0), T.Floor.FootScrimEnd));
        Gradient("FloorTopScrim", left, foot, (WithAlpha(b, A(solid ? T.Accessibility.HighContrastScrim : T.Floor.TopScrim)), 0), (WithAlpha(b, 0), 1));
        Gradient("BannerFootScrim", foot, left, (b, 0), (WithAlpha(b, A(T.Floor.BannerFootMidDim)), T.Floor.BannerFootMid), (WithAlpha(b, 0), T.Floor.BannerFootEnd));
        Gradient("DockScrim", foot, left, (b, 0), (WithAlpha(b, A(T.Floor.DockScrimDim)), T.Floor.DockScrimFull), (WithAlpha(b, A(solid ? T.Floor.DockScrimDim : T.Floor.DockScrimName)), T.Floor.DockScrimNameAt), (WithAlpha(b, 0), 1));
    }

    /// <summary>A shade in the top right corner: even as far as <paramref name="hold"/> of its radius, then softly gone at its edge.</summary>
    private void Corner(string key, Color color, double hold)
    {
        var stops = new[] { (color, 0), (color, hold), (WithAlpha(color, (byte)(color.A / 2)), (1 + hold) / 2), (WithAlpha(color, 0), 1.0) };
        if (TryGetValue(key, out var existing) && existing is RadialGradientBrush g && g.GradientStops.Count == stops.Length)
        {
            for (int i = 0; i < stops.Length; i++) g.GradientStops[i].Color = stops[i].Item1;
            return;
        }
        var corner = new RelativePoint(1, 0, RelativeUnit.Relative);
        var whole = new RelativeScalar(1, RelativeUnit.Relative);
        var brush = new RadialGradientBrush { Center = corner, GradientOrigin = corner, RadiusX = whole, RadiusY = whole };
        foreach (var (c, at) in stops) brush.GradientStops.Add(new GradientStop(c, at));
        this[key] = brush;
    }

    /// <summary>An ellipse of light (or shade), strongest at its centre, <paramref name="half"/> half way out and gone at its edge: a gradient, never a blur.</summary>
    private void Glow(string key, double centreY, Color color, Color half)
    {
        if (TryGetValue(key, out var existing) && existing is RadialGradientBrush g && g.GradientStops.Count == 3)
        {
            g.GradientStops[0].Color = color;
            g.GradientStops[1].Color = half;
            g.GradientStops[2].Color = WithAlpha(half, 0);
            return;
        }
        var centre = new RelativePoint(0.5, centreY, RelativeUnit.Relative);
        this[key] = new RadialGradientBrush
        {
            Center = centre,
            GradientOrigin = centre,
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(System.Math.Max(centreY, 1 - centreY), RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(color, 0),
                new GradientStop(half, 0.5),
                new GradientStop(WithAlpha(half, 0), 1),
            },
        };
    }
}

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Couch.Core.Design;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design;

/// <summary>
/// The design tokens (Couch.Core.Design.DesignTokens) as Avalonia resources, so XAML uses the
/// same values as code and tests without anyone retyping them. Merged into the application's
/// resources in App.axaml; use them with {DynamicResource Key}. The keys are listed in
/// docs/DESIGN-SYSTEM.md.
/// </summary>
public sealed partial class DesignResources : ResourceDictionary
{
    public DesignResources() : this(T.Themes.Dark) { }

    /// <summary>The resources in one theme (the gallery shows every theme side by side with these).</summary>
    public DesignResources(T.ThemePalette palette) : this(palette, AccessibilityLook.Standard) { }

    /// <summary>The resources in one theme and accessibility look (the gallery's Accessibility page shows each side by side).</summary>
    public DesignResources(T.ThemePalette palette, AccessibilityLook look)
    {
        Theme = palette;
        Palette = palette;
        Look = look;
        var font = new FontFamily(CouchFonts.FamilyUri);
        this["CouchFont"] = font;
        // Figures that change in place (times, the clock, percentages, counts on a chart) are
        // tabular: every digit is as wide as every other, so "1:09:11" never jiggles as it counts.
        this["TabularFigures"] = new FontFeatureCollection { new FontFeature { Tag = "tnum", Value = 1 } };
        ApplyType(look);

        foreach (var s in T.Space.All) this["Space" + s.Name] = s.Value;
        foreach (var r in T.Radius.All) this["Radius" + r.Name] = new CornerRadius(r.Value);

        this["SafeMargin"] = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical);
        // The safe area, with the hint bar's whole bottom band (Size.HintBarReserve, from the screen's edge) kept free.
        this["SafeMarginAboveHints"] = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, T.Size.HintBarReserve);
        this["PageWidth"] = T.ReferenceWidth;
        this["PageHeight"] = T.ReferenceHeight;

        // With an ambient backdrop, the top shelf's sharp art melts into it over its lower part
        // (an opacity mask: only its alpha counts).
        this["TopShelfFade"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Colors.Black, 0.45), new GradientStop(Colors.Transparent, 1) },
        };
        // ...and its side scrim (behind the text) clears just above the edge, so no line shows where the shelf ends.
        this["TopShelfSideFade"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Colors.Black, 0.8), new GradientStop(Colors.Transparent, 1) },
        };

        // A row of tiles hides what has scrolled past its first column: the tile before the focused
        // one would otherwise peek, cut, at the screen's left edge. The fade ends where the lifted
        // first tile begins (the safe margin less the lift's growth), so the focus is never faded.
        double lead = T.SafeArea.Horizontal - T.Size.TileWideWidth * (T.Focus.Scale - 1) / 2 - T.Space.Xs;
        this["RowLeadFade"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(lead, 0, RelativeUnit.Absolute),
            // Clear up to the previous tile's right edge (the safe margin less the gap), then in.
            GradientStops = { new GradientStop(Colors.Transparent, (T.SafeArea.Horizontal - T.Size.TileGap) / lead), new GradientStop(Colors.Black, 1) },
        };

        // Home's rows fade in under the shelf's foot (HeroRows): the soft edge of the rows' viewport.
        this["ShelfEdgeFade"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(0, T.Size.ShelfEdgeFade, RelativeUnit.Absolute),
            GradientStops = { new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.Black, 1) },
        };

        // A scroller under a fixed header fades its content out over its top edge (PageParts.FadeTopEdge).
        this["ScrollTopFade"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(0, T.Size.ScrollFade, RelativeUnit.Absolute),
            GradientStops = { new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.Black, 1) },
        };

        // Paddings of the core controls, made only from the spacing scale.
        this["PaddingButton"] = new Thickness(T.Space.Xl, T.Space.S);
        this["PaddingRow"] = new Thickness(T.Space.L, T.Space.S);
        this["PaddingTileCaption"] = new Thickness(T.Space.M, T.Space.Xxl, T.Space.M, T.Space.M);
        // An action tile's icon: in the caption's side inset, as far from the top as the caption is from the foot.
        this["InsetTileMark"] = new Thickness(T.Space.M, T.Space.L, 0, 0);
        this["InsetTileIcon"] = new Thickness(T.Space.M, T.Space.M, 0, 0);
        // A tile's logo: in the caption's inset, its foot one caption line above the tile's, so the
        // play time that comes up on focus sits under it, never over it.
        this["InsetTileLogo"] = new Thickness(T.Space.M, 0, 0, T.Space.M + T.Type.Caption.LineHeight + T.Space.Xs);
        this["PaddingTileCaptionUnderLogo"] = new Thickness(T.Space.M, 0, T.Space.M, T.Space.M);
        this["TileFeatureWidth"] = T.Size.TileFeatureWidth;
        this["TileFeatureHeight"] = T.Size.TileFeatureHeight;
        this["TileLogoMaxWidth"] = T.Size.TileWideWidth * T.Size.TileLogoWidthShare;
        this["TileLogoMaxHeight"] = T.Size.TileWideHeight * T.Size.TileLogoHeightShare;
        this["PaddingDialog"] = new Thickness(T.Space.Xxl);
        this["PaddingToast"] = new Thickness(T.Space.L, T.Space.M);
        this["PaddingGlass"] = new Thickness(T.Space.Xl);
        this["PaddingChip"] = new Thickness(T.Space.L, 0);
        this["PaddingTextField"] = new Thickness(T.Space.L, T.Space.S);
        this["InsetChipIcon"] = new Thickness(0, 0, T.Space.Xs, 0);
        this["InsetCaret"] = new Thickness(T.Space.Xxs, 0, 0, 0);
        this["InsetIconEnd"] = new Thickness(0, 0, T.Space.L, 0);
        this["InsetValueStart"] = new Thickness(T.Space.L, 0, 0, 0);
        this["RowValueMaxWidth"] = T.Size.RowValueMaxWidth;
        this["InsetActionsTop"] = new Thickness(0, T.Space.M, 0, 0);
        this["InsetToastIcon"] = new Thickness(0, 0, T.Space.M, 0);
        this["InsetShelfActions"] = new Thickness(0, T.Space.L, 0, 0);

        this["ButtonHeight"] = T.Size.ButtonHeight;
        this["ButtonMinWidth"] = T.Size.ButtonMinWidth;
        this["RowHeight"] = T.Size.RowHeight;
        this["QuietRowHeight"] = T.Size.QuietRowHeight;
        this["MenuRowHeight"] = T.Size.MenuRowHeight;
        this["RowMaxWidth"] = T.Size.RowMaxWidth;
        this["TileWidth"] = T.Size.TileWidth;
        this["TileHeight"] = T.Size.TileHeight;
        this["TileShelfWidth"] = T.Size.TileShelfWidth;
        this["TileShelfHeight"] = T.Size.TileShelfHeight;
        this["TileWideWidth"] = T.Size.TileWideWidth;
        this["TileWideHeight"] = T.Size.TileWideHeight;
        // A web app's tile (CouchAppTile, Core AppTileLook): the site's icon on a light plate, or its letter, centred above the caption.
        this["AppIconSize"] = AppTileLook.IconSize;
        this["AppIconPlate"] = AppTileLook.IconPlate;
        this["AppMonogramSize"] = AppTileLook.MonogramSize;
        this["AppMonogramLineHeight"] = AppTileLook.MonogramLineHeight;
        this["InsetAppIcon"] = new Thickness(T.Space.M, T.Space.L, T.Space.M, 0);
        // No art, so no scrim to fade in: the caption needs no tall top padding.
        this["PaddingAppTileCaption"] = new Thickness(T.Space.M);
        this["RadiusAppIconPlate"] = new CornerRadius(T.Radius.Card);
        this["AppIconPlateFill"] = new SolidColorBrush(ToColor(T.Colors.TextPrimary.WithOpacity(AppTileLook.PlateOpacity)));
        this["KeySize"] = T.Size.KeySize;
        this["KeyWideWidth"] = T.Size.KeyWidth(2);
        this["KeySpaceWidth"] = T.Size.KeyWidth(4);
        this["ChipHeight"] = T.Size.ChipHeight;
        // The age-rating badge (RatingBadge): a thin outline round Caption text, never a fill.
        this["RatingBadgeStroke"] = new Thickness(T.Size.RatingBadgeStroke);
        this["PaddingRatingBadge"] = new Thickness(T.Size.RatingBadgePadX, T.Size.RatingBadgePadY);
        this["RadiusRatingBadge"] = new CornerRadius(T.Radius.Cover);
        this["InsetRatingBadge"] = new Thickness(0, 0, T.Space.M, 0);
        this["SidePanelWidth"] = T.Size.SidePanelWidth;
        this["CaretWidth"] = T.Size.CaretWidth;
        this["ToastWidth"] = T.Size.ToastWidth;
        this["TopShelfHeight"] = T.Size.TopShelfHeight;
        this["ShelfLogoHeight"] = T.Size.ShelfLogoHeight;
        this["ShelfSynopsisLines"] = T.Size.ShelfSynopsisLines;
        this["ShelfLogoWidth"] = T.Size.ShelfLogoWidth;
        this["ShelfLogoCompactHeight"] = T.Size.ShelfLogoCompactHeight;
        // The shelf's compact text (name and details once focus is down in the rows) sits this far above the shelf's lower edge.
        this["ShelfCompactMargin"] = new Thickness(T.SafeArea.Horizontal, 0, T.SafeArea.Horizontal, T.Space.Xl);
        this["IconSize"] = T.Size.IconSize;
        this["ChevronSize"] = T.Size.ChevronSize;
        this["TopShelfTextWidth"] = T.Size.TopShelfTextWidth;
        this["IconLargeSize"] = T.Size.IconLargeSize;
        this["ToggleWidth"] = T.Size.ToggleWidth;
        this["ToggleHeight"] = T.Size.ToggleHeight;
        this["ToggleKnob"] = T.Size.ToggleKnob;
        this["ToggleKnobMargin"] = new Thickness(T.Size.ToggleInset);
        this["SliderTrackOpacity"] = T.Size.SliderTrackOpacity;
        this["SliderDimmedOpacity"] = T.Size.SliderDimmedOpacity;
        this["InsetSliderBar"] = new Thickness(0, T.Size.SliderBarGap, 0, T.Space.Xxs);
        // A slider row is a list row with its bar under the title: the same sides, a little more above and below.
        this["PaddingSliderRow"] = new Thickness(T.Space.L, T.Space.M);
        this["SideColumnWidth"] = T.Size.SideColumnWidth;
        this["PaddingTextField"] = new Thickness(T.Space.L, T.Space.S);
        // The error card's padding: the dialog's (Xxl), so the longest card fits above the hint bar's band.
        this["PaddingError"] = new Thickness(T.Space.Xxl);

        // Media controls (Design/MediaControls.axaml).
        this["ProgressHeight"] = T.Size.ProgressHeight;
        this["RadiusProgress"] = new CornerRadius(T.Size.ProgressHeight / 2);
        this["PosterWidth"] = T.Size.PosterWidth;
        this["PosterHeight"] = T.Size.PosterHeight;
        this["BadgeSize"] = T.Size.BadgeSize;
        this["BadgeIconSize"] = T.Size.BadgeSize - 2 * T.Space.Xs;
        this["RadiusBadge"] = new CornerRadius(T.Size.BadgeSize / 2);
        this["NotInstalledArt"] = T.Material.NotInstalledArt;
        this["PlayerBarWidth"] = T.Size.PlayerBarWidth;
        this["UpNextWidth"] = T.Size.UpNextWidth;
        this["NoticeIconSize"] = T.Size.IconSize * 2;
        this["NoticeMedallionSize"] = T.Size.NoticeMedallion;
        this["InsetTileProgress"] = new Thickness(T.Space.M, 0, T.Space.M, T.Space.M);
        this["InsetBadge"] = new Thickness(T.Space.S);
        this["InsetThumbEnd"] = new Thickness(0, 0, T.Space.L, 0);
        ApplyPalette(palette);
    }

    /// <summary>The theme chosen (Theme, AccentColor), before the accessibility look.</summary>
    public T.ThemePalette Theme { get; private set; }

    /// <summary>The colours these resources show now: the theme in the accessibility look (high contrast).</summary>
    public T.ThemePalette Palette { get; private set; }

    /// <summary>The accessibility look these resources show (text size, reduced motion, high contrast).</summary>
    public AccessibilityLook Look { get; private set; }

    /// <summary>
    /// Switches to another accessibility look, live: the type scale and line limits (text
    /// size), and every colour (high contrast). Text and controls use DynamicResource, so they
    /// follow; pages that measure their text reflow on the next layout.
    /// </summary>
    public void ApplyLook(AccessibilityLook look)
    {
        Look = look;
        ApplyType(look);
        ApplyPalette(Theme);
    }

    /// <summary>The type scale and the line limits that depend on it, at the look's text size.</summary>
    private void ApplyType(AccessibilityLook look)
    {
        foreach (var tv in T.Type.All)
        {
            var step = look.Step(tv);
            this[$"Type{step.Name}Size"] = step.Size;
            this[$"Type{step.Name}LineHeight"] = step.LineHeight;
            this[$"Type{step.Name}Weight"] = (FontWeight)(int)step.Weight;
            this[$"Type{step.Name}Tracking"] = step.TrackingEm * step.Size;
        }
        this["TileTitleMaxLines"] = T.Type.TileTitleMaxLines;
        this["TileCaptionMaxLines"] = T.Type.TileCaptionMaxLines;
        this["RowTitleMaxLines"] = look.TextSize == Couch.Core.Design.TextSize.Larger ? T.Type.RowTitleMaxLinesAtLarger : 1;
        // At Larger text a row grows for a title on two lines; never below RowHeight (its MinHeight).
        this["RowFixedHeight"] = look.TextSize == Couch.Core.Design.TextSize.Larger ? double.NaN : T.Size.RowHeight;
        this["QuietRowFixedHeight"] = look.TextSize == Couch.Core.Design.TextSize.Larger ? double.NaN : T.Size.QuietRowHeight;
        this["MenuRowFixedHeight"] = look.TextSize == Couch.Core.Design.TextSize.Larger ? double.NaN : T.Size.MenuRowHeight;
        // The shelf's name sits in the logo's fixed box (ShelfLogoHeight): as many Headline lines as fit, at most two.
        this["ShelfTitleMaxLines"] = look.Lines(2, T.Size.ShelfLogoHeight, T.Type.Headline);
        this["TypedHeight"] = System.Math.Ceiling(look.Step(T.Type.Display).Size * T.Floor.TypedLine);
        this["TypedCaretWidth"] = T.Floor.TypedCaretWidth;
        this["TypedCaretHeight"] = look.Step(T.Type.Display).Size * T.Floor.TypedCaret;
        this["CaretHeight"] = look.Step(T.Type.Subtitle).LineHeight;
        // An inline slider row's title and value columns (the speakers), wide enough for "Right
        // surround" and "+10 dB" at body size, grown with the text so the bars still line up.
        double body = look.Step(T.Type.Body).Size / T.Type.Body.Size;
        this["SliderInlineTitleWidth"] = T.Size.SliderInlineTitleWidth * body;
        this["SliderInlineValueWidth"] = T.Size.SliderInlineValueWidth * body;
        // Dialogs and error cards keep their shape in lines: bigger text gets a wider card (by the
        // scale twice: as many words per line, the lines no taller in total), up to the safe width.
        this["DialogWidth"] = Math.Min(T.Size.DialogWidth * look.TextScale * look.TextScale, T.ReferenceWidth - 2 * T.SafeArea.Horizontal);
        this["FloorTitleMaxLines"] = T.Type.FloorTitleMaxLines;
        ApplyFloorSizes(look);
        // Panels, dialogs and toasts are told apart by their fill and shadow; only high contrast draws their edge.
        this["PanelEdge"] = new Thickness(look.HighContrast ? T.Size.Hairline : 0);
        this["FocusOutlineThickness"] = new Thickness(look.FocusOutline);
        // A tile's own focus ring (thin, white, off its edge); none in high contrast, which outlines every control in the accent.
        double ring = look.HighContrast ? 0 : T.Focus.TileRingWidth;
        double ringOut = ring == 0 ? 0 : T.Focus.TileRingGap + ring;
        this["TileRingThickness"] = new Thickness(ring);
        this["RowRingThickness"] = new Thickness(ring);
        this["TileRingMargin"] = new Thickness(-ringOut);
        this["TileRingRadius"] = new CornerRadius(T.Radius.Cover + ringOut);
    }

    /// <summary>
    /// Switches every colour to another theme, live (in the current accessibility look). Brushes
    /// are changed in place (not replaced), so a control that looked one up from code once
    /// still follows the theme.
    /// </summary>
    public void ApplyPalette(T.ThemePalette theme)
    {
        Theme = theme;
        var palette = Look.Palette(theme);
        Palette = palette;
        // Secondary text inside a control that turns paper on focus: its foreground at TextSecondary's opacity.
        this["SecondaryOpacity"] = palette.TextSecondary.A / 255.0;
        foreach (var c in palette.All)
        {
            var color = ToColor(c.Value);
            this[c.Name + "Color"] = color;
            if (TryGetValue(c.Name, out var existing) && existing is SolidColorBrush brush) brush.Color = color;
            else this[c.Name] = new SolidColorBrush(color);
        }
        // The controller glyphs (the hint bar): the same in every theme.
        foreach (var c in T.Colors.Glyphs)
        {
            var color = ToColor(c.Value);
            if (TryGetValue(c.Name, out var existing) && existing is SolidColorBrush brush) brush.Color = color;
            else this[c.Name] = new SolidColorBrush(color);
        }
        var top = new RelativePoint(0, 0, RelativeUnit.Relative);
        var bottom = new RelativePoint(0, 1, RelativeUnit.Relative);
        var right = new RelativePoint(1, 0, RelativeUnit.Relative);
        var shadow = ToColor(T.Colors.Shadow);
        this["ShadowRest"] = new BoxShadows(new BoxShadow { OffsetY = T.Focus.RestShadowOffsetY, Blur = T.Focus.RestShadowBlur, Color = shadow });
        this["ShadowLift"] = new BoxShadows(new BoxShadow { OffsetY = T.Focus.ShadowOffsetY, Blur = T.Focus.ShadowBlur, Color = shadow });
        // The shadow's own colour at no strength, never Colors.Transparent: that is white with no
        // alpha, and halfway to the lifted shadow it was a pale glow, a white flash round every key
        // and button as focus came and went (seen on a TV, 2026-12-15, the search keyboard).
        this["ShadowNone"] = new BoxShadows(new BoxShadow { OffsetY = T.Focus.RestShadowOffsetY, Blur = T.Focus.RestShadowBlur, Color = Color.FromArgb(0, shadow.R, shadow.G, shadow.B) });

        // The specular highlight on a focused surface: light from the top left, gone by the middle.
        var spec = ToColor(T.Colors.Specular);
        Gradient("SpecularBrush", top, new RelativePoint(0.75, 1, RelativeUnit.Relative),
            (spec, 0), (Color.FromArgb(0, spec.R, spec.G, spec.B), 0.55));

        // The track a progress bar fills: white at the disabled-text level, so it reads on art and on glass.
        Solid("ProgressTrack", ToColor(palette.TextDisabled));
        // A chosen chip (a filter that is on) while focus is elsewhere: a lighter neutral, never the accent.
        // A focused tile's ring, and the dim over every other tile while one has focus (T.Focus).
        // Maru's wood (MaruLook.Wood): the mark under the tab you are on, and any other quiet touch of the brand.
        Solid("WoodBrush", ToColor(Couch.Core.Design.MaruLook.Wood));
        Solid("TileRing", WithAlpha(ToColor(T.Colors.TextPrimary), T.Focus.TileRingAlpha));
        ApplyFloorColors(palette);
        Solid("UnfocusedTileDim", WithAlpha(ToColor(palette.BgBase), A(T.Focus.UnfocusedTileDim)));

        // The player's overlay over video: the picture darkens towards the top and bottom edges
        // so the title and the time read on any frame; the middle stays clear.
        var b = ToColor(palette.BgBase);
        // High contrast holds the edge's strength over the part the words sit in (the outer half).
        double playerHold = palette.HighContrast ? 0.5 : 0;
        Gradient("PlayerTopScrim", top, bottom, (WithAlpha(b, A(palette.PlayerTopDim)), 0), (WithAlpha(b, A(palette.PlayerTopDim)), playerHold), (WithAlpha(b, 0), 1));
        Gradient("PlayerBottomScrim", top, bottom, (WithAlpha(b, 0), 0), (WithAlpha(b, A(palette.PlayerBottomDim)), 1 - playerHold), (WithAlpha(b, A(palette.PlayerBottomDim)), 1));
        // A list's ends on a solid panel (ScrollEdgeFade.OnSolid): the panel's own colour over the rows.
        var solid = ToColor(palette.BgOverlay);
        Gradient("SolidFadeTop", top, bottom, (WithAlpha(solid, 255), 0), (WithAlpha(solid, 0), 1));
        Gradient("SolidFadeBottom", top, bottom, (WithAlpha(solid, 0), 0), (WithAlpha(solid, 255), 1));
        // Paused: the whole picture dims a little under the title and time (tvOS), never to black.
        Solid("PlayerPauseDim", WithAlpha(b, 102));


        // Under a tile's caption: clear at its top, at CaptionDim from where its words start, so a
        // title reads over white art.
        // Under a tile's logo: a soft fade up from the foot, lighter than the caption's band (the
        // logo carries its own edge; the band only keeps a pale logo off pale art).
        Gradient("TileLogoScrim", top, bottom, (WithAlpha(b, 0), T.Material.LogoScrimFrom), (WithAlpha(b, A(T.Material.LogoScrimDim)), 1));
        Gradient("CaptionScrim", top, bottom, (WithAlpha(b, 0), 0), (WithAlpha(b, A(palette.CaptionDim)), T.Material.CaptionTextFrom), (WithAlpha(b, A(palette.CaptionDim)), 1));
        // Ink as deep as the hints need where they stand (HintBarTests), the base itself at the foot.
        Gradient("TopShelfScrim", top, bottom, (WithAlpha(b, 0), 0.35), (WithAlpha(b, A(T.Material.HintsInkDim)), T.Material.HintsWordsAt), (WithAlpha(b, 255), 1));
        // From the left, behind the shelf's text: strong where the text is, clear by three quarters
        // across. High contrast holds its strength over the whole text column.
        byte shelf = A(palette.ShelfTextDim);
        if (palette.HighContrast)
            Gradient("TopShelfSideScrim", top, right, (WithAlpha(b, shelf), 0), (WithAlpha(b, shelf), T.Material.ShelfTextReach), (WithAlpha(b, 0), Math.Min(1, T.Material.ShelfTextReach + 0.25)));
        else
            Gradient("TopShelfSideScrim", top, right, (WithAlpha(b, shelf), 0), (WithAlpha(b, 160), 0.35), (WithAlpha(b, 0), 0.75));
        // With an ambient backdrop the shelf's art melts into it instead of into the base: the
        // scrim darkens behind the text (as much as the backdrop's own scrim) and clears again
        // at the shelf's lower edge, so there is no seam where the backdrop continues.
        var amb = ToColor(palette.AmbientScrim);
        Gradient("TopShelfAmbientScrim", top, bottom, (WithAlpha(b, 0), 0.35), (amb, 0.8), (WithAlpha(b, 0), 1));
        // Over the whole ambient backdrop (page-sized), on top of AmbientScrim: clear behind the
        // shelf's art, then deepening so the rows sit on near-black, not on the art's colour
        // (about 85 % base under the first row, whatever the art).
        // Over full-bleed art (page-sized): clear over the picture, deepening to warm ink from the shelf's
        // foot so the rows' titles and the tiles' edges read over whatever the art is.
        // No mask under it (a page-sized mask costs every frame at 4K): it ends on the base itself.
        Gradient("TopShelfFullBleedScrim", top, bottom, (WithAlpha(b, 0), T.Material.FullBleedFrom), (WithAlpha(b, A(T.Material.FullBleedRowsDim)), T.Material.FullBleedRowsAt), (WithAlpha(b, A(T.Material.FullBleedFoot)), T.Material.HintsWordsAt), (WithAlpha(b, A(T.Material.FullBleedFoot)), 1));
        Gradient("AmbientRowsScrim", top, bottom, (WithAlpha(b, 0), 0.3), (WithAlpha(b, 170), 0.58), (WithAlpha(b, 200), 1));
        // A details page's hero (a game's art at full size): the top and the right edge darken
        // towards the corner, so very bright art (a white sky) never blows out on the TV. Each
        // takes the base to HeroEdgeDim at its edge; in the top-right corner the two together
        // keep pure white under about 70 %.
        var dim = (byte)Math.Round(255 * T.Material.HeroEdgeDim);
        Gradient("HeroTopScrim", top, bottom, (WithAlpha(b, dim), 0), (WithAlpha(b, 0), T.Material.HeroEdgeReach));
        Gradient("HeroSideScrim", right, top, (WithAlpha(b, dim), 0), (WithAlpha(b, 0), T.Material.HeroEdgeReach));
        // Under a picture shown full screen: clear above, the base at about 80 %
        // at the foot, so its one line reads over any picture.
        Gradient("PictureFootFade", top, bottom, (WithAlpha(b, 0), 0), (WithAlpha(b, 200), 1));
        // An action tile (class "action": Surprise me): the accent at ActionTileTint in the top-left
        // corner, fading to the raised surface; opaque, so the page never shows through.
        var raised = ToColor(palette.BgRaised);
        Gradient("TileAction", top, new RelativePoint(1, 1, RelativeUnit.Relative),
            (Mix(ToColor(palette.BgControl), ToColor(palette.Accent), T.Material.ActionTileTint), 0), (raised, 1));
        // A tile without artwork: an ink card, lit a little from its top left corner.
        Gradient("TilePlaceholder", top, new RelativePoint(1, 1, RelativeUnit.Relative),
            (ToColor(palette.BgControl), 0), (ToColor(palette.BgRaised), 1));
        // Art mode (the screensaver): the base behind the corner clock and the picture's name,
        // held from where the words can be at their highest down to the bottom edge, clear above,
        // so the words read over any picture (high contrast: at least its scrim strength).
        byte corner = A(palette.HighContrast ? Math.Max(T.ArtMode.CornerScrimDim, T.Accessibility.HighContrastScrim) : T.ArtMode.CornerScrimDim);
        Gradient("ArtModeCornerScrim", top, bottom, (WithAlpha(b, 0), T.ArtMode.CornerScrimFrom), (WithAlpha(b, corner), T.ArtMode.CornerScrimFull), (WithAlpha(b, corner), 1));
        // Art mode's dimming: pure black over everything, its opacity the share taken away.
        Solid("ArtModeDim", Color.FromRgb(0, 0, 0));
        // The recap's cards: the base over the card's picture, so its big words read over any art.
        Solid("RecapBackdropDim", WithAlpha(b, A(palette.HighContrast ? Math.Max(T.Recap.BackdropDim, T.Accessibility.HighContrastScrim) : T.Recap.BackdropDim)));
    }

    private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    /// <summary>The colour <paramref name="share"/> of the way from <paramref name="from"/> to <paramref name="to"/>, opaque.</summary>
    private static Color Mix(Color from, Color to, double share) => Color.FromArgb(255,
        (byte)Math.Round(from.R + (to.R - from.R) * share),
        (byte)Math.Round(from.G + (to.G - from.G) * share),
        (byte)Math.Round(from.B + (to.B - from.B) * share));

    private static byte A(double opacity) => (byte)Math.Round(255 * Math.Clamp(opacity, 0, 1));

    private void Solid(string key, Color color)
    {
        if (TryGetValue(key, out var existing) && existing is SolidColorBrush brush) brush.Color = color;
        else this[key] = new SolidColorBrush(color);
    }

    /// <summary>A gradient resource: made once, then its stops are recoloured (and moved) in place.</summary>
    private void Gradient(string key, RelativePoint start, RelativePoint end, params (Color Color, double Offset)[] stops)
    {
        if (TryGetValue(key, out var existing) && existing is LinearGradientBrush g && g.GradientStops.Count == stops.Length)
        {
            for (int i = 0; i < stops.Length; i++)
            {
                g.GradientStops[i].Color = stops[i].Color;
                g.GradientStops[i].Offset = stops[i].Offset;
            }
            return;
        }
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach (var (color, offset) in stops) brush.GradientStops.Add(new GradientStop(color, offset));
        this[key] = brush;
    }

    /// <summary>Paper (TextPrimary): for what is drawn by hand, where a resource cannot be looked up. Never pure white.</summary>
    public static IImmutableBrush Paper { get; } = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(ToColor(T.Colors.TextPrimary));

    public static Color ToColor(DesignColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);
}

/// <summary>
/// The one typeface, Wanted Sans (SIL OFL 1.1), shipped in Assets/Fonts and registered in
/// Program.cs. It carries Hangul, so 마루 is drawn in the same face as the name.
/// </summary>
public static class CouchFonts
{
    public const string CollectionKey = "fonts:Maru";
    public const string FamilyUri = CollectionKey + "#" + T.Type.FontFamily;
    public static readonly FontFamily Family = new(FamilyUri);

    /// <summary>Registers the bundled faces: every application builder calls this (the program, the tests' harness), or text falls back to Windows' own font.</summary>
    public static void Register(FontManager fonts) =>
        fonts.AddFontCollection(new Avalonia.Media.Fonts.EmbeddedFontCollection(new Uri(CollectionKey), new Uri("avares://Maru/Assets/Fonts")));

    /// <summary>
    /// The Hangul of the wordmark (마루): Wanted Sans has it, so this is the same family.
    /// </summary>
    public static readonly FontFamily Hangul = Family;

    /// <summary>Always true: the bundled face has the Hangul (kept for the wordmark's callers).</summary>
    public static bool HangulAvailable => true;
}

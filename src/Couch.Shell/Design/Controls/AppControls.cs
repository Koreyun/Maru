using System;
using Avalonia;
using Avalonia.Media;
using Couch.Core.Design;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// A web app's tile: the wide tile of every Home row,
/// with the site's own icon (<see cref="Glyph"/>, fetched from the site, never shipped) on a light
/// plate, or its letter (<see cref="Monogram"/>, Display type) when it has none, centred above the
/// caption, on a wash of the site's colour (<see cref="Tint"/>; Core AppTileLook keeps white text
/// at AA on it in every theme). It lifts and takes focus like every tile.
/// </summary>
public class CouchAppTile : CouchTile
{
    public static readonly StyledProperty<string?> MonogramProperty = AvaloniaProperty.Register<CouchAppTile, string?>(nameof(Monogram));
    public static readonly StyledProperty<IImage?> GlyphProperty = AvaloniaProperty.Register<CouchAppTile, IImage?>(nameof(Glyph));
    public static readonly StyledProperty<string?> TintProperty = AvaloniaProperty.Register<CouchAppTile, string?>(nameof(Tint));

    /// <summary>The letter shown when there is no icon.</summary>
    public string? Monogram { get => GetValue(MonogramProperty); set => SetValue(MonogramProperty, value); }

    /// <summary>The site's icon, or null (the monogram shows).</summary>
    public IImage? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    /// <summary>The site's colour, "#RRGGBB"; null or empty: the quiet placeholder gradient.</summary>
    public string? Tint { get => GetValue(TintProperty); set => SetValue(TintProperty, value); }

    /// <summary>The gradient's two colours in use (tests check the contrast).</summary>
    public (DesignColor Top, DesignColor Foot) Stops { get; private set; }

    public CouchAppTile()
    {
        Classes.Add("wide");
        Paint();
    }

    private Avalonia.Controls.TextBlock? _monogram;
    private Avalonia.Controls.Border? _caption;

    protected override void OnApplyTemplate(Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _monogram = e.NameScope.Find("PART_Monogram") as Avalonia.Controls.TextBlock;
        _caption = e.NameScope.Find("PART_Caption") as Avalonia.Controls.Border;
    }

    /// <summary>
    /// The letter keeps to the room the caption leaves: a long name on two lines at a larger text
    /// size makes the caption taller, and the letter shrinks (never below half its size) rather
    /// than run into the words.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        if (_monogram is null || _caption is null) return size;
        double height = double.IsNaN(Height) ? availableSize.Height : Height;
        if (double.IsInfinity(height)) return size;
        double room = height - _caption.DesiredSize.Height - _monogram.Margin.Top - _monogram.Margin.Bottom;
        double line = Math.Clamp(Math.Floor(room), AppTileLook.MonogramLineHeight / 2, AppTileLook.MonogramLineHeight);
        if (Math.Abs(_monogram.LineHeight - line) < 0.5) return size;
        _monogram.LineHeight = line;
        _monogram.FontSize = line * AppTileLook.MonogramSize / AppTileLook.MonogramLineHeight;
        return base.MeasureOverride(availableSize);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TintProperty) Paint();
    }

    private void Paint()
    {
        Stops = AppTileLook.Stops(Tint, ShellTheme.Current);
        if (string.IsNullOrEmpty(Tint) || !AppTileLook.TryParse(Tint, out _))
        {
            ClearValue(BackgroundProperty); // the theme's placeholder gradient
            return;
        }
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(DesignResources.ToColor(Stops.Top), 0),
                new GradientStop(DesignResources.ToColor(Stops.Foot), 1),
            },
        };
    }
}

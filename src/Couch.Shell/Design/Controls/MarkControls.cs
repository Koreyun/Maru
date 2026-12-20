using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// Your own rating as stars (game details, the rating row of X): <see cref="Maximum"/> stars of
/// the icon set's star (IconStar), the first <see cref="Value"/> in the text colour, the rest in
/// the disabled text's opacity, so 0 reads as "not rated". Drawn, not typed: the type face has no
/// star. Never focusable; it is a fact, or the value of a row that is.
/// </summary>
public class StarRating : Control
{
    public static readonly StyledProperty<int> ValueProperty = AvaloniaProperty.Register<StarRating, int>(nameof(Value));
    public static readonly StyledProperty<int> MaximumProperty = AvaloniaProperty.Register<StarRating, int>(nameof(Maximum), 5);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<StarRating>();

    static StarRating()
    {
        AffectsRender<StarRating>(ValueProperty, MaximumProperty, ForegroundProperty);
        AffectsMeasure<StarRating>(MaximumProperty);
    }

    public StarRating()
    {
        Focusable = false;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
    }

    public int Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public int Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    /// <summary>How opaque an empty star is (the disabled text's opacity).</summary>
    public static double EmptyOpacity => T.Colors.TextDisabled.A / 255.0;

    // IconStar is drawn on the icon set's 32 x 32 grid.
    private const double IconGrid = 32;

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Max(0, Maximum) * T.Size.StarSize + Math.Max(0, Maximum - 1) * T.Size.StarGap, T.Size.StarSize);

    public override void Render(DrawingContext context)
    {
        if (Application.Current?.TryGetResource("IconStar", null, out var g) != true || g is not Geometry star) return;
        var brush = Foreground ?? DesignResources.Paper;
        double scale = T.Size.StarSize / IconGrid;
        for (int i = 0; i < Maximum; i++)
        {
            double x = i * (T.Size.StarSize + T.Size.StarGap);
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, 0)))
            {
                if (i < Value) context.DrawGeometry(brush, null, star);
                else using (context.PushOpacity(EmptyOpacity)) context.DrawGeometry(brush, null, star);
            }
        }
    }
}

/// <summary>
/// The rating row in X's options: "Your rating" with stars where a stepper has its number;
/// Left and Right take a star away or add one (0 is "not rated"), as every stepper row does.
/// </summary>
public class CouchRatingRow : CouchStepperRow
{
    public CouchRatingRow()
    {
        Minimum = 0;
        Maximum = Couch.Library.Games.GameMarks.MaxRating;
        // What a screen reader or a test reads; the row itself draws stars.
        Formatter = n => n == 0 ? "Not rated" : $"{n} of {Maximum}";
    }
}

/// <summary>
/// A QR code for a link ("Open on your phone"), dark on a soft light square (Colors.QrDark,
/// QrLight) of Size.QrSide with the standard's quiet zone, each module a whole number of design
/// pixels so the TV draws it crisp. Made in-process (<see cref="QrMatrix"/>); never focusable.
/// </summary>
public class QrCodeView : Control
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<QrCodeView, string?>(nameof(Text));

    static QrCodeView() => AffectsRender<QrCodeView>(TextProperty);

    public QrCodeView()
    {
        Focusable = false;
        Width = Height = T.Size.QrSide;
    }

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <summary>The modules for <see cref="Text"/> (null with no text).</summary>
    public QrMatrix? Modules { get; private set; }

    /// <summary>One module's side in design pixels (whole), so the code is never blurred between pixels.</summary>
    public double ModuleSize => Modules is { } m ? Math.Floor(T.Size.QrSide / (m.Size + 2 * QrMatrix.QuietZone)) : 0;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
            Modules = change.GetNewValue<string?>() is { Length: > 0 } text ? QrMatrix.Encode(text) : null;
    }

    public override void Render(DrawingContext context)
    {
        var light = new SolidColorBrush(Color.FromUInt32(T.Colors.QrLight.Argb));
        context.DrawRectangle(light, null, new Rect(0, 0, T.Size.QrSide, T.Size.QrSide), T.Radius.Cover, T.Radius.Cover);
        if (Modules is not { } m) return;
        double module = ModuleSize;
        double origin = Math.Floor((T.Size.QrSide - m.Size * module) / 2);
        var dark = new SolidColorBrush(Color.FromUInt32(T.Colors.QrDark.Argb));
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            // One rectangle per run of dark modules in a row: one path, so no seams between modules.
            for (int y = 0; y < m.Size; y++)
            {
                for (int x = 0; x < m.Size; x++)
                {
                    if (!m[x, y]) continue;
                    int start = x;
                    while (x + 1 < m.Size && m[x + 1, y]) x++;
                    double left = origin + start * module, top = origin + y * module, right = origin + (x + 1) * module, bottom = top + module;
                    g.BeginFigure(new Point(left, top), true);
                    g.LineTo(new Point(right, top));
                    g.LineTo(new Point(right, bottom));
                    g.LineTo(new Point(left, bottom));
                    g.EndFigure(true);
                }
            }
        }
        context.DrawGeometry(dark, null, geometry);
    }
}

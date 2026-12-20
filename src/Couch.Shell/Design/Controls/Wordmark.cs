using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Couch.Core.Design;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// Maru's wordmark: the name in Wanted Sans SemiBold with
/// slightly open tracking, and 마루 beside it, smaller and quieter, in the same face. Drawn the same way by the loading screen (Draw) and
/// shown as a control on About and in the gallery. Every value is in MaruLook.
/// </summary>
public sealed class Wordmark : Control
{
    /// <summary>The wordmark's size (the Latin letters' font size), design px.</summary>
    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<Wordmark, double>(nameof(Size), MaruLook.AboutWordmarkSize);

    public static readonly StyledProperty<bool> ShowHangulProperty =
        AvaloniaProperty.Register<Wordmark, bool>(nameof(ShowHangul), true);

    static Wordmark() => AffectsMeasure<Wordmark>(SizeProperty, ShowHangulProperty);

    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public bool ShowHangul { get => GetValue(ShowHangulProperty); set => SetValue(ShowHangulProperty, value); }

    private sealed record Layout(FormattedText[] Letters, double Track, FormattedText? Hangul, double Gap, double Width, double Baseline, double Height);

    private static Color Paper(byte alpha)
    {
        var c = DesignTokens.Colors.TextPrimary;
        return Color.FromArgb(alpha, c.R, c.G, c.B);
    }

    private static Layout Build(double size, bool hangul, byte alpha)
    {
        var brush = new SolidColorBrush(Paper(alpha));
        var face = new Typeface(CouchFonts.Family, FontStyle.Normal, (FontWeight)(int)MaruLook.WordmarkWeight);
        string word = MaruLook.Wordmark;
        var letters = new FormattedText[word.Length];
        double track = size * MaruLook.WordmarkTrackingEm, width = track * (word.Length - 1), baseline = 0, height = 0;
        for (int i = 0; i < word.Length; i++)
        {
            letters[i] = new FormattedText(word[i].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush);
            width += letters[i].WidthIncludingTrailingWhitespace;
            baseline = Math.Max(baseline, letters[i].Baseline);
            height = Math.Max(height, letters[i].Height);
        }
        FormattedText? h = null;
        double gap = 0;
        if (hangul && CouchFonts.HangulAvailable)
        {
            byte soft = (byte)(alpha * DesignTokens.Colors.TextSecondary.A / 255.0);
            h = new FormattedText(Couch.Core.Brand.AppNameHangul, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(CouchFonts.Hangul), size * MaruLook.HangulShare, new SolidColorBrush(Paper(soft)));
            gap = size * MaruLook.HangulGapShare;
            width += gap + h.WidthIncludingTrailingWhitespace;
        }
        return new(letters, track, h, gap, width, baseline, height);
    }

    /// <summary>Draws the wordmark centred on <paramref name="centerX"/> with its baseline at <paramref name="baseline"/>.</summary>
    public static void Draw(DrawingContext ctx, double centerX, double baseline, double size, byte alpha, bool hangul = true)
    {
        if (size <= 0 || alpha == 0) return;
        var l = Build(size, hangul, alpha);
        double x = centerX - l.Width / 2;
        foreach (var letter in l.Letters)
        {
            ctx.DrawText(letter, new Point(x, baseline - letter.Baseline));
            x += letter.WidthIncludingTrailingWhitespace + l.Track;
        }
        if (l.Hangul is { } h) ctx.DrawText(h, new Point(x - l.Track + l.Gap, baseline - h.Baseline));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var l = Build(Size, ShowHangul, 255);
        return new Size(l.Width, l.Height);
    }

    public override void Render(DrawingContext ctx)
    {
        var l = Build(Size, ShowHangul, 255);
        Draw(ctx, Bounds.Width / 2, l.Baseline, Size, 255, ShowHangul);
    }
}

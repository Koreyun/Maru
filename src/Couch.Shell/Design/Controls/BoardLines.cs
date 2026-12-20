using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Couch.Core.Design;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// Maru's floor under the top shelf: a band of very faint horizontal seams, closer together
/// towards the top like boards seen in perspective (MaruLook.Seams), fading out at both ends.
/// Hairlines of white at a few percent: a calm rhythm under the art, never lines you notice.
/// The top shelf template puts it along its lower edge; the gallery's Maru page shows it.
/// </summary>
public sealed class BoardLines : Control
{
    /// <summary>The seams' strongest white alpha (of 255).</summary>
    public static readonly StyledProperty<byte> SeamAlphaProperty =
        AvaloniaProperty.Register<BoardLines, byte>(nameof(SeamAlpha), MaruLook.ShelfSeamAlpha);

    static BoardLines() => AffectsRender<BoardLines>(SeamAlphaProperty);

    public BoardLines()
    {
        Height = MaruLook.ShelfBoardsHeight;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
        IsHitTestVisible = false;
    }

    public byte SeamAlpha { get => GetValue(SeamAlphaProperty); set => SetValue(SeamAlphaProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        var edge = MaruLook.BoardEdge;
        foreach (var s in MaruLook.Seams())
        {
            byte a = (byte)System.Math.Round(SeamAlpha * s.Strength);
            if (a == 0) continue;
            var c = Color.FromArgb(a, edge.R, edge.G, edge.B);
            var clear = Color.FromArgb(0, edge.R, edge.G, edge.B);
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(clear, 0), new GradientStop(c, 0.18), new GradientStop(c, 0.82), new GradientStop(clear, 1) },
            };
            double y = System.Math.Round(s.Y * h) + 0.5;
            ctx.DrawLine(new Pen(brush, 1), new Point(0, y), new Point(w, y));
        }
    }
}

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// A list of rows without boxes: plain words with a hairline between two rows,
/// and paper only behind the row that has focus, which reaches past the words on both sides. As a
/// <see cref="Side"/> list there are no hairlines, the words are quiet, and a short wood bar marks the
/// row whose page is shown beside it.
/// </summary>
public sealed class QuietRows : StackPanel
{
    public QuietRows()
    {
        Spacing = T.Size.QuietRowGap;
        Margin = new Thickness(T.Space.L);
        _lines = new Lines(this) { IsHitTestVisible = false };
        VisualChildren.Add(_lines); // drawn with the rows, never one of them
        AddHandler(GotFocusEvent, (_, _) => _lines.InvalidateVisual(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, (_, _) => _lines.InvalidateVisual(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private readonly Lines _lines;
    private bool _side;

    /// <summary>The list at the left that chooses what the page shows.</summary>
    public bool Side
    {
        get => _side;
        set
        {
            _side = value;
            Classes.Set("side", value);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _lines.Measure(availableSize);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        _lines.Arrange(new Rect(size));
        _lines.InvalidateVisual();
        return size;
    }

    private sealed class Lines(QuietRows rows) : Control
    {
        public override void Render(DrawingContext context) => rows.DrawLines(context);
    }

    private static bool Quiet(Control c) => c is CouchListRow { IsVisible: true } && !c.IsKeyboardFocusWithin && !c.Classes.Contains("focus-preview");

    private void DrawLines(DrawingContext context)
    {
        if (Side)
        {
            if (!this.TryFindResource("WoodBrush", ActualThemeVariant, out var wood)) return;
            foreach (var row in Children)
                if (Quiet(row) && row.Classes.Contains("selected"))
                    context.DrawRectangle((IBrush?)wood, null, new RoundedRect(new Rect(row.Bounds.Left, row.Bounds.Center.Y - T.Size.SideMarkHeight / 2, T.Floor.SillHeight, T.Size.SideMarkHeight), T.Floor.SillRadius));
            return;
        }
        if (!this.TryFindResource("RowLine", ActualThemeVariant, out var line)) return;
        for (int i = 1; i < Children.Count; i++)
        {
            Control over = Children[i - 1], under = Children[i];
            if (!Quiet(over) || !Quiet(under)) continue;
            context.FillRectangle((IBrush)line!, new Rect(over.Bounds.Left + T.Space.L, Math.Round((over.Bounds.Bottom + under.Bounds.Top) / 2), Math.Max(0, over.Bounds.Width - 2 * T.Space.L), T.Size.Hairline));
        }
    }
}

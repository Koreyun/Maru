using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Shell.Host;
using C = Couch.Core.Design.DesignTokens.Chart;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// A figure (DESIGN-SYSTEM "Data and charts"): a big number in Headline and what it counts under
/// it as a field label (Caption, tertiary): "212" over "hours played". Never focusable.
/// </summary>
public sealed class StatFigure : StackPanel
{
    public StatFigure(string number, string label)
    {
        Spacing = C.FigureGap;
        Focusable = false;
        var big = new TextBlock { Text = number, TextWrapping = TextWrapping.NoWrap };
        big.Classes.Add("headline");
        big.Classes.Add("numeric");
        Number = big;
        Label = PageParts.FieldLabel(label);
        Children.Add(big);
        Children.Add(Label);
    }

    public TextBlock Number { get; }
    public TextBlock Label { get; }
}

/// <summary>One bar of a chart: its label under it, its value, and whether it is the one that matters (drawn in the accent, its value written over it).</summary>
public sealed record ChartBar(string Label, double Value, bool Highlight, string ValueText);

/// <summary>
/// A bar chart, the one way Maru draws numbers over time (DESIGN-SYSTEM "Data and charts"):
/// bars on one baseline, no grid, no axis, no legend. Every bar is <c>TextDisabled</c> but the
/// highlighted one, in the accent (the only colour), with its value written over it, the only
/// number on the chart; each bar's short label sits under the baseline. A bar with any value at
/// all is at least <see cref="C.MinBar"/> high, so it never reads as none. Never focusable.
/// </summary>
public sealed class BarChart : Grid
{
    public BarChart(IReadOnlyList<ChartBar> bars)
    {
        Focusable = false;
        Bars = bars;
        double max = bars.Count == 0 ? 0 : bars.Max(b => b.Value);
        // Room over the tallest bar for its value at the largest text size.
        RowDefinitions = new RowDefinitions(FormattableString.Invariant($"{C.Height + T.Type.Caption.LineHeight * T.Accessibility.LargerScale + T.Space.Xs},{C.Baseline},Auto"));
        ColumnSpacing = C.BarGap;
        RowSpacing = T.Space.Xs;
        for (int i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            double height = max <= 0 || bar.Value <= 0 ? 0 : System.Math.Max(C.MinBar, C.Height * bar.Value / max);
            var column = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            if (bar.Highlight && bar.ValueText.Length > 0)
            {
                // Its value just over it, with the room of three bars so it is never squeezed
                // (kept inside the chart at either end).
                var value = new TextBlock
                {
                    Text = bar.ValueText,
                    TextWrapping = TextWrapping.NoWrap,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : i == bars.Count - 1 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, height + T.Space.Xs),
                };
                value.Classes.Add("caption");
                value.Classes.Add("secondary");
                int from = System.Math.Clamp(i - 1, 0, System.Math.Max(0, bars.Count - 3));
                SetColumn(value, from);
                SetColumnSpan(value, System.Math.Min(3, bars.Count));
                Value = value;
                Children.Add(value);
            }
            column.Children.Add(new Border
            {
                Height = height,
                CornerRadius = new CornerRadius(C.BarRadius),
                Background = ScreenCanvas.Resource<IBrush>(bar.Highlight ? "Accent" : "TextDisabled"),
                Tag = "bar",
            });
            SetColumn(column, i);
            Children.Add(column);
            var label = PageParts.FieldLabel(bar.Label);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.TextWrapping = TextWrapping.NoWrap;
            SetColumn(label, i);
            SetRow(label, 2);
            Children.Add(label);
        }
        var baseline = new Border { Background = ScreenCanvas.Resource<IBrush>("TextDisabled") };
        SetRow(baseline, 1);
        SetColumnSpan(baseline, System.Math.Max(1, bars.Count));
        Children.Add(baseline);
    }

    public IReadOnlyList<ChartBar> Bars { get; }

    /// <summary>The one value written on the chart (over the highlighted bar), or null.</summary>
    public TextBlock? Value { get; private set; }

    /// <summary>The bars as drawn (tests).</summary>
    public IEnumerable<Border> BarShapes => Children.OfType<StackPanel>().SelectMany(s => s.Children.OfType<Border>());
}

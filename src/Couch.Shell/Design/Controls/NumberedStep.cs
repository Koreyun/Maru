using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>One step of a numbered list: its number ("2.", null for none) and what to do.</summary>
public sealed record NumberedStepItem(string? Number, string Text);

/// <summary>
/// One numbered step ("1." then what to do): the number in a column of its own and the words
/// wrapping under themselves, never back under the number (a hanging indent). Every step of a
/// list starts its words on one line: the number column is shared (<see cref="NumberColumn"/>)
/// inside the nearest panel with <c>Grid.IsSharedSizeScope</c>, so "1." and "7." and a bold
/// current step all line up. The error card's what-to-do, setup's steps and its step list, and
/// the video player's steps by hand use it (overnight UI polish, 2026-12-09: the second line
/// ran back under "1.", and the lists put one or two spaces after the number).
/// </summary>
public sealed class CouchNumberedStep : Grid
{
    /// <summary>The shared size group of the number column.</summary>
    public const string NumberColumn = "CouchStepNumber";

    public static readonly StyledProperty<string?> NumberProperty = AvaloniaProperty.Register<CouchNumberedStep, string?>(nameof(Number));
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<CouchNumberedStep, string?>(nameof(Text));

    public string? Number { get => GetValue(NumberProperty); set => SetValue(NumberProperty, value); }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <summary>The number ("1.") and the words, for a page to set their lines and trimming.</summary>
    public TextBlock NumberView { get; } = new();
    public TextBlock TextView { get; } = new() { TextWrapping = TextWrapping.Wrap };

    public CouchNumberedStep() : this(null, null) { }

    /// <param name="classes">The type classes of both the number and the words ("body", "body secondary").</param>
    public CouchNumberedStep(string? number, string? text, string classes = "body")
    {
        ColumnDefinitions =
        [
            new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = NumberColumn },
            new ColumnDefinition(GridLength.Star),
        ];
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            NumberView.Classes.Add(c);
            TextView.Classes.Add(c);
        }
        // The gap after the number lives on the number, so a step with none starts flush (one step is an instruction, not a list).
        NumberView.Margin = new Thickness(0, 0, T.Space.S, 0);
        NumberView.VerticalAlignment = VerticalAlignment.Top;
        SetColumn(TextView, 1);
        Children.Add(NumberView);
        Children.Add(TextView);
        Number = number;
        Text = text;
        Show();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NumberProperty || change.Property == TextProperty) Show();
    }

    private void Show()
    {
        NumberView.Text = Number;
        NumberView.IsVisible = !string.IsNullOrEmpty(Number);
        TextView.Text = Text;
    }

    /// <summary>A list's steps, numbered "1.", "2." …; a single step has no number.</summary>
    public static System.Collections.Generic.List<NumberedStepItem> Numbered(System.Collections.Generic.IReadOnlyList<string> steps)
    {
        var list = new System.Collections.Generic.List<NumberedStepItem>();
        for (int i = 0; i < steps.Count; i++) list.Add(new(steps.Count == 1 ? null : $"{i + 1}.", steps[i]));
        return list;
    }
}

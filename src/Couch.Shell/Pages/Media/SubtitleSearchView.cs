using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.Gallery;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// The "Find subtitles" list on the 1920 x 1080 canvas, drawn the way the player's panel is:
/// solid glass at the top safe area, the heading and what it is for, then either the results
/// (a <see cref="CouchBadgeRow"/> each: the language, the release under it, "Matches this file"
/// for a hash match; six at a time) or one sentence for the state (with the spinner while it
/// works), and the downloads left today at the foot. It never takes focus: the focused line is
/// drawn with the shared focus look from the view model, so it works over the
/// video (the player's overlay window) and on a film's page alike.
/// </summary>
public sealed class SubtitleSearchView : UserControl
{
    private readonly SubtitleSearchViewModel _vm;
    private readonly GlassPanel _panel = new();
    private readonly TextBlock _for = Host.PageParts.Subtitle("");
    private readonly StackPanel _body = new() { Spacing = T.Space.Xs, Width = T.Size.PlayerPanelColumnWidth, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _quota = G.Text("", "caption tertiary");

    public SubtitleSearchView(SubtitleSearchViewModel vm)
    {
        _vm = vm;
        Width = T.ReferenceWidth;
        Height = T.ReferenceHeight;
        IsHitTestVisible = false;
        Focusable = false;

        _panel.Classes.Add("solid");
        // As wide as its column, as the player's panel: not half-empty glass across the film.
        _panel.HorizontalAlignment = HorizontalAlignment.Left;
        _panel.VerticalAlignment = VerticalAlignment.Top;
        _panel.Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0);
        // The one page header (its title and what it is for), inside the glass.
        _for.TextWrapping = TextWrapping.NoWrap;
        _for.TextTrimming = TextTrimming.CharacterEllipsis;
        _panel.Content = new StackPanel
        {
            Spacing = T.Space.L, // six results fit over the bar
            Children =
            {
                Host.PageParts.PageHeader(SubtitleWords.Heading, _for),
                _body,
                _quota,
            },
        };
        Content = _panel;
        _vm.Changed += Render;
        Render();
    }

    public SubtitleSearchViewModel ViewModel => _vm;

    /// <summary>Stops following the view model.</summary>
    public void Detach() => _vm.Changed -= Render;

    /// <summary>The result lines as drawn (for tests).</summary>
    public IReadOnlyList<CouchBadgeRow> RowsShown => _body.GetLogicalDescendants().OfType<CouchBadgeRow>().ToList();

    /// <summary>The state's sentence as drawn, or null (for tests).</summary>
    public string? MessageShown => RowsShown.Count > 0 ? null : _body.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault()?.Text;

    private void Render()
    {
        _for.Text = _vm.For;
        _for.IsVisible = _vm.For.Length > 0;
        _body.Children.Clear();
        if (_vm.State == SubtitleSearchState.Results && _vm.Rows.Count > 0)
        {
            int first = _vm.FirstVisible;
            for (int i = first; i < Math.Min(_vm.Rows.Count, first + SubtitleSearchViewModel.VisibleRows); i++)
            {
                var row = Row(_vm.Rows[i]);
                if (i == _vm.FocusedIndex) row.Classes.Add("focus-preview");
                _body.Children.Add(row);
            }
            FitAboveTheBar();
        }
        else _body.Children.Add(Message(_vm.Message ?? "", _vm.IsBusy));
        _quota.Text = _vm.QuotaLine;
        _quota.IsVisible = _vm.QuotaLine is not null;
    }

    /// <summary>
    /// At Larger text six lines reached past the player's bar and over the timeline: lines are
    /// left off, the farthest from the focused one first, until the panel ends above the room the
    /// player keeps for its bar at the text size in use (Size.PlayerBarRoom). The focused line always stays.
    /// </summary>
    private void FitAboveTheBar()
    {
        double room = T.ReferenceHeight - T.Size.PlayerBarRoom(Design.ShellAccessibility.Current.TextScale);
        while (_body.Children.Count > 1)
        {
            // A removed line marks only the list for measuring; the panel above it is measured anew too.
            for (Visual? v = _body; v is not null && v != this; v = v.GetVisualParent()) (v as Layoutable)?.InvalidateMeasure();
            _panel.InvalidateMeasure();
            _panel.Measure(new Size(T.ReferenceWidth, double.PositiveInfinity));
            if (_panel.DesiredSize.Height <= room + 0.5) return;
            var rows = _body.Children.OfType<CouchBadgeRow>().ToList();
            int focused = rows.FindIndex(r => r.Classes.Contains("focus-preview"));
            // Lines after the focus go first when it is nearer the top, else lines before it.
            _body.Children.Remove(focused < rows.Count - 1 - focused ? rows[^1] : rows[0]);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Render(); // the look's text size is known now
    }

    /// <summary>A result line: the language (and SDH), the release under it, the badge for a hash match.</summary>
    internal static CouchBadgeRow Row(SubtitleRow r) => new()
    {
        Title = r.Title,
        Value = r.Release.Length > 0 ? r.Release : null,
        ValueBelow = r.Release.Length > 0,
        Badge = r.MatchesFile ? SubtitleWords.Badge : null,
        Focusable = false,
        HorizontalAlignment = HorizontalAlignment.Left,
        Width = T.Size.PlayerPanelColumnWidth,
        MaxWidth = T.Size.PlayerPanelColumnWidth, // the panel's column, not the settings rows' cap
    };

    private static Control Message(string text, bool busy)
    {
        var line = G.Text(text, "body secondary");
        line.TextWrapping = TextWrapping.Wrap;
        line.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = busy ? T.Space.L : 0 };
        if (busy) grid.Children.Add(new CouchSpinner { VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        return grid;
    }
}

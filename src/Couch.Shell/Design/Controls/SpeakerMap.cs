using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>Where a speaker stands in the room on <see cref="CouchSpeakerMap"/>.</summary>
public enum SpeakerPlace { Front, Left, Right }

/// <summary>
/// One speaker on the map: its name (Title) over what it is set to ("60 ms · 0 dB"). Selected (the speaker
/// whose rows have focus) it takes the accent outline, as focus does everywhere; off, it fades.
/// </summary>
public sealed class CouchSpeakerTile : Border
{
    private readonly TextBlock _name = new() { TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    // Wraps rather than trims: a surround with no device of its own said "Plays from th…"
    // (overnight sweep, 2026-12-14), and Larger text cut it shorter still.
    private readonly TextBlock _detail = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private bool _selected;

    public CouchSpeakerTile(SpeakerPlace place)
    {
        Place = place;
        _name.Classes.Add("label");
        _detail.Classes.Add("caption");
        _detail.Classes.Add("secondary");
        CornerRadius = new CornerRadius(T.Radius.Cover);
        Padding = new Thickness(T.Space.M, T.Space.S);
        BorderThickness = new Thickness(2);
        Child = new StackPanel { Spacing = T.Space.Xxs, VerticalAlignment = VerticalAlignment.Center, Children = { _name, _detail } };
        this.Bind(BackgroundProperty, this.GetResourceObservable("BgControl"));
        Select(false);
    }

    public SpeakerPlace Place { get; }

    public string Title { get => _name.Text ?? ""; set => _name.Text = value; }
    public string Detail { get => _detail.Text ?? ""; set => _detail.Text = value; }
    public bool IsSelected => _selected;

    /// <summary>Off (muted, or no device): faded, so the speakers still playing stand out.</summary>
    public bool IsOff { get => Opacity < 1; set => Opacity = value ? 0.4 : 1; }

    public void Select(bool on)
    {
        _selected = on;
        this.Bind(BorderBrushProperty, this.GetResourceObservable(on ? "Accent" : "GlassEdge"));
    }
}

/// <summary>
/// The room seen from above for the Speaker sync page: the front (the soundbar under the TV) at
/// the top, the two surrounds either side of where you sit. It only shows; the rows beside it
/// change things. Design system: the gallery's "Speaker sync" page shows it.
/// </summary>
public sealed class CouchSpeakerMap : Border
{
    private readonly Dictionary<SpeakerPlace, CouchSpeakerTile> _tiles = [];

    public CouchSpeakerMap()
    {
        CornerRadius = new CornerRadius(T.Radius.Card);
        Padding = new Thickness(T.Space.Xl);
        Width = 640;
        BorderThickness = new Thickness(1);
        this.Bind(BackgroundProperty, this.GetResourceObservable("BgRaised"));
        this.Bind(BorderBrushProperty, this.GetResourceObservable("GlassEdge"));

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            ColumnSpacing = T.Space.L,
            RowSpacing = T.Space.Xxl,
            MinHeight = 360,
        };
        foreach (var place in new[] { SpeakerPlace.Front, SpeakerPlace.Left, SpeakerPlace.Right })
            _tiles[place] = new CouchSpeakerTile(place);

        var front = _tiles[SpeakerPlace.Front];
        front.HorizontalAlignment = HorizontalAlignment.Center;
        front.MinWidth = 240;
        Grid.SetColumnSpan(front, 3);
        grid.Children.Add(front);

        var you = new TextBlock { Text = "You", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        you.Classes.Add("caption");
        you.Classes.Add("tertiary");
        var seat = new Border
        {
            CornerRadius = new CornerRadius(T.Radius.Pill),
            Padding = new Thickness(T.Space.L, T.Space.Xs),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            Child = you,
        };
        seat.Bind(BorderBrushProperty, seat.GetResourceObservable("GlassEdge"));
        Grid.SetRow(seat, 2);
        Grid.SetColumn(seat, 1);
        grid.Children.Add(seat);

        foreach (var (place, column) in new[] { (SpeakerPlace.Left, 0), (SpeakerPlace.Right, 2) })
        {
            var tile = _tiles[place];
            Grid.SetRow(tile, 2);
            Grid.SetColumn(tile, column);
            grid.Children.Add(tile);
        }
        Child = grid;
    }

    public CouchSpeakerTile this[SpeakerPlace place] => _tiles[place];

    /// <summary>Outlines one speaker (null: none).</summary>
    public void Select(SpeakerPlace? place)
    {
        foreach (var (p, tile) in _tiles) tile.Select(p == place);
    }
}

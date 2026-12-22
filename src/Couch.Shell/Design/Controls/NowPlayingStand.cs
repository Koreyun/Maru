using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// The album that plays, standing large on Music's floor: its lamp is up while the music plays and
/// turned down while it is paused, as Home's is while focus is elsewhere. Not focusable: the buttons
/// beside it are. With no cover it is an ink card with the wood mark every cover without art has, and a note.
/// </summary>
public sealed class NowPlayingStand : Panel
{
    private readonly FloorLight _lamp;
    private readonly Image _art = new() { Stretch = Stretch.UniformToFill };
    // The last album, under the new one while it fades in.
    private readonly Image _was = new() { Stretch = Stretch.UniformToFill };
    private System.IDisposable? _fading;
    private bool _playing;
    private readonly PathIcon _note;
    private readonly Border _mark = new()
    {
        Width = T.Floor.SillWidth,
        Height = T.Floor.SillHeight,
        CornerRadius = new CornerRadius(T.Floor.SillRadius),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(T.Space.L),
    };

    public NowPlayingStand()
    {
        IsHitTestVisible = false;
        ClipToBounds = false;
        Width = T.Floor.MusicArt;
        Height = T.Floor.MusicArt;
        _lamp = new FloorLight(T.Floor.MusicArt, T.Floor.MusicArt)
        {
            Opacity = T.Floor.LampAway,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(-T.Floor.LampReach / 2, 0, -T.Floor.LampReach / 2, -T.Floor.LampHeight),
        };
        _note = new PathIcon { Width = T.Size.IconSize * 2, Height = T.Size.IconSize * 2 };
        _note.Bind(PathIcon.DataProperty, _note.GetResourceObservable("IconMusic"));
        _note.Bind(Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty, _note.GetResourceObservable("TextTertiary"));
        _mark.Bind(Border.BackgroundProperty, _mark.GetResourceObservable("WoodBrush"));
        var cover = new Border { ClipToBounds = true, CornerRadius = new CornerRadius(T.Radius.Cover), Child = new Panel { Children = { _note, _mark, _was, _art } } };
        cover.Bind(Border.BackgroundProperty, cover.GetResourceObservable("TilePlaceholder"));
        var shadow = new Border { CornerRadius = new CornerRadius(T.Radius.Cover) };
        shadow.Bind(Border.BoxShadowProperty, shadow.GetResourceObservable("FloorShadowLow"));
        Children.Add(_lamp);
        Children.Add(Glow("FloorContact", T.Floor.ContactReach, T.Floor.ContactHeight, T.Floor.ContactHeight / 2));
        Children.Add(shadow);
        Children.Add(cover);
    }

    /// <summary>The album's cover. Another one fades in over the last (ArtworkChange), as every large picture does.</summary>
    public IImage? Source
    {
        get => _art.Source;
        set
        {
            if (ReferenceEquals(_art.Source, value)) return;
            _fading?.Dispose();
            _fading = null;
            _was.Source = IsLoaded && value is not null ? _art.Source : null;
            _art.Transitions = null;
            _art.Opacity = 1;
            _art.Source = value;
            _note.IsVisible = _mark.IsVisible = value is null;
            if (_was.Source is null) return;
            _art.Opacity = 0;
            _art.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.ArtworkChangeTime, Easing = CouchMotion.ArtworkChangeEasing }];
            _art.Opacity = 1;
            _fading = MotionEnd.Then(this, CouchMotion.ArtworkChangeTime, () => _art.Opacity >= 1, () => _was.Source = null);
        }
    }

    /// <summary>The last album still shows under the new one (tests).</summary>
    public bool Fading => _was.Source is not null;

    /// <summary>The music plays: the lamp is up.</summary>
    public bool Playing
    {
        get => _playing;
        set
        {
            if (_playing == value) return;
            _playing = value;
            CouchMotion.TakeOver(_lamp, IsLoaded ? CouchMotion.FadeIn() : null);
            _lamp.Opacity = value ? 1 : T.Floor.LampAway;
        }
    }

    // Centred on the floor line, this panel's foot, and reaching past its sides.
    private static Border Glow(string brush, double reach, double height, double below)
    {
        var b = new Border
        {
            Height = height,
            Width = T.Floor.MusicArt + reach,
            Margin = new Thickness(-reach / 2, 0, -reach / 2, -below),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable(brush));
        return b;
    }
}

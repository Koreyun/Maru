using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Couch.Core.Idle;
using Couch.Shell.Host;
using A = Couch.Core.Design.DesignTokens.ArtMode;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>One picture of art mode: its name for the corner, and how to get it (decoded off the interface thread, once).</summary>
public sealed record ArtSlide(string Title, Func<Task<Bitmap?>> Load);

/// <summary>
/// Art mode, the screensaver: the
/// library's artwork full screen, one picture every <see cref="A.Hold"/> with a long cross-fade,
/// panning slowly; a small clock and the picture's name in a bottom corner on their scrim, moving
/// a step every minute against burn-in; a black layer over it all that dims it.
///
/// Cheap by design: one timer, at <see cref="A.PanFramesPerSecond"/> while it pans (1 s without
/// the pan, with reduced motion), works out everything from the time since it came up
/// (Core ArtModeLayout); the cross-fades and the dim are opacity transitions; the next picture is
/// decoded a few seconds early, off the interface thread; nothing runs while it is hidden or
/// paused (the TV is off). It lays out on the 1920 x 1080 design canvas.
/// </summary>
public sealed class ArtModeView : UserControl
{
    /// <summary>The next picture starts decoding this long before it is due.</summary>
    public static readonly TimeSpan PreloadAhead = TimeSpan.FromSeconds(5);

    private readonly Panel _pictures = new();
    private readonly Border _a = Layer(), _b = Layer();
    private readonly StackPanel _text = new() { Spacing = T.Space.Xxs, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _clock = Text("subtitle secondary numeric");
    private readonly TextBlock _name = Text("caption secondary");
    private readonly Border _dim = new() { Opacity = 0, IsHitTestVisible = false };
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private IReadOnlyList<ArtSlide> _slides = [];
    private DateTime _start;
    private int _slide = -1;
    private Border _front, _back;
    private (int Slide, Task<Bitmap?> Task)? _next;
    private long _textStep = -1;
    private string _clockText = "";
    private bool _hiding;

    public ArtModeView()
    {
        _front = _a;
        _back = _b;
        IsVisible = false;
        IsHitTestVisible = false;
        Focusable = false;
        _pictures.Children.Add(_a);
        _pictures.Children.Add(_b);
        _text.Children.Add(_clock);
        _text.Children.Add(_name);
        var canvas = new Panel
        {
            Width = T.ReferenceWidth,
            Height = T.ReferenceHeight,
            ClipToBounds = true,
            Background = ScreenCanvas.Resource<IBrush>("BgBase"),
            Children =
            {
                _pictures,
                new Border { Background = ScreenCanvas.Resource<IBrush>("ArtModeCornerScrim"), IsHitTestVisible = false },
                _text,
                _dim,
            },
        };
        _dim.Background = ScreenCanvas.Resource<IBrush>("ArtModeDim");
        _dim.Transitions = [Fade(A.Dim)];
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = canvas };
        _timer.Tick += (_, _) => Step();
    }

    /// <summary>The time (UTC); tests and captures set their own.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    /// <summary>The clock's time of day as it is shown (local).</summary>
    public Func<DateTime> LocalClock { get; set; } = () => DateTime.Now;

    /// <summary>Pan the pictures (off with reduced motion: they only cross-fade).</summary>
    public bool Pan { get; set; } = true;

    /// <summary>Opacity changes happen at once (captures, tests): no transitions.</summary>
    public bool Still { get; set; }

    /// <summary>Art mode is up (shown or fading in), not hidden.</summary>
    public bool Showing => IsVisible && !_hiding;

    /// <summary>The timer runs (it never does while hidden or with the TV off).</summary>
    public bool Running => _timer.IsEnabled;

    /// <summary>How often the timer steps: the pan's rate, or once a second without the pan.</summary>
    public TimeSpan TickInterval => _timer.Interval;

    /// <summary>How the corner text is placed now (tests).</summary>
    public ArtTextPlace TextPlace { get; private set; }

    /// <summary>The picture's name in the corner, and the clock.</summary>
    public string ShownTitle => _name.Text ?? "";
    public string ShownClock => _clock.Text ?? "";

    /// <summary>How bright the screen is now (1 until dimmed).</summary>
    public double Brightness => 1 - _dim.Opacity;

    /// <summary>What was done so far: pan steps, pictures changed, text moves, decodes asked for (the cost test).</summary>
    public (int PanSteps, int Crossfades, int TextMoves, int Loads) Counts { get; private set; }

    /// <summary>The corner text (tests measure it).</summary>
    public Control CornerText => _text;

    /// <summary>Comes up over everything with the first picture.</summary>
    public void Show(IReadOnlyList<ArtSlide> slides)
    {
        _slides = slides;
        _start = Clock();
        _slide = -1;
        _textStep = -1;
        _hiding = false;
        _next = null;
        _front.Opacity = 1;
        _back.Opacity = 0;
        Picture(_front, null);
        Picture(_back, null);
        _name.Text = "";
        _dim.Transitions = null;
        _dim.Opacity = 0;
        if (!Still) _dim.Transitions = [Fade(A.Dim)];
        Transitions = Still ? null : [Fade(A.FadeIn)];
        Opacity = 0;
        IsVisible = true;
        if (Still) Opacity = 1;
        else Dispatcher.UIThread.Post(() => { if (!_hiding) Opacity = 1; }, DispatcherPriority.Render);
        if (_slides.Count > 0) _next = (0, Load(0));
        Step();
        Resume();
    }

    /// <summary>Dims to <paramref name="brightness"/> (0 to 1) over the Dim motion.</summary>
    public void Dim(double brightness) => _dim.Opacity = Math.Clamp(1 - brightness, 0, 1);

    /// <summary>The TV is off: nothing moves or runs until <see cref="Resume"/> or <see cref="Hide"/>.</summary>
    public void Pause() => _timer.Stop();

    public void Resume()
    {
        if (!IsVisible || _hiding) return;
        _timer.Interval = Pan ? TimeSpan.FromSeconds(1 / A.PanFramesPerSecond) : TimeSpan.FromSeconds(1);
        _timer.Start();
    }

    /// <summary>Goes at once (a press), the page under it exactly as it was; the pictures are let go.</summary>
    public void Hide()
    {
        if (!IsVisible) return;
        _timer.Stop();
        _hiding = true;
        Transitions = Still ? null : [Fade(A.FadeOut)];
        Opacity = 0;
        if (Still) Gone();
        else DispatcherTimer.RunOnce(Gone, A.FadeOut.Duration + TimeSpan.FromMilliseconds(50));
    }

    private void Gone()
    {
        if (!_hiding) return; // shown again meanwhile
        IsVisible = false;
        Picture(_front, null);
        Picture(_back, null);
        _next = null;
        _slides = [];
    }

    /// <summary>One step of the timer: which picture, where the pan is, where the text is. Tests call it with their own clock.</summary>
    public void Step()
    {
        var since = Clock() - _start;
        if (since < TimeSpan.Zero) since = TimeSpan.Zero;
        int slide = ArtModeLayout.SlideAt(since);
        var into = ArtModeLayout.IntoSlide(since);
        if (_slides.Count > 0)
        {
            // The picture due (or, for the very first, whichever was asked for) once it is decoded.
            if (slide != _slide && _next is { } due && (due.Slide == slide % _slides.Count || _slide < 0) && due.Task.IsCompleted) CrossTo(slide, due.Slide, due.Task.Result);
            else if (_slide < 0 && _next is null) _next = (0, Load(0));
            // Decode the next picture a little ahead, once.
            if (into >= A.Hold - PreloadAhead && (_next is null || _next.Value.Slide != (slide + 1) % _slides.Count))
                _next = ((slide + 1) % _slides.Count, Load(slide + 1));
        }
        if (Pan && _slide >= 0)
        {
            Shift(_front, ArtModeLayout.PanOffset(_slide, ArtModeLayout.IntoSlide(since) + (slide > _slide ? A.Hold : TimeSpan.Zero)));
            if (_back.Opacity > 0) Shift(_back, ArtModeLayout.PanOffset(_slide - 1, into + A.Hold));
            Counts = Counts with { PanSteps = Counts.PanSteps + 1 };
        }
        long step = since.Ticks / A.ShiftEvery.Ticks;
        string clock = LocalClock().ToString("t", CultureInfo.CurrentCulture);
        if (step != _textStep || clock != _clockText)
        {
            _textStep = step;
            _clockText = clock;
            _clock.Text = clock;
            Place(ArtModeLayout.TextAt(since));
            Counts = Counts with { TextMoves = Counts.TextMoves + 1 };
        }
    }

    private void CrossTo(int slide, int index, Bitmap? picture)
    {
        // A picture that could not be read is skipped: the last one stays a turn longer.
        if (picture is null && _slide >= 0) { _slide = slide; return; }
        bool first = _slide < 0;
        _slide = slide;
        _name.Text = _slides[index].Title;
        if (first)
        {
            Picture(_front, picture);
            Shift(_front, Pan ? ArtModeLayout.PanOffset(slide, TimeSpan.Zero) : 0);
            return;
        }
        // The new picture comes in on the back layer, which then becomes the front.
        (_front, _back) = (_back, _front);
        Picture(_front, picture);
        Shift(_front, Pan ? ArtModeLayout.PanOffset(slide, TimeSpan.Zero) : 0);
        _pictures.Children.Remove(_front);
        _pictures.Children.Add(_front);
        _front.Transitions = null;
        _front.Opacity = 0;
        _back.Opacity = 1;
        Counts = Counts with { Crossfades = Counts.Crossfades + 1 };
        if (Still)
        {
            _front.Opacity = 1;
            _back.Opacity = 0;
            Picture(_back, null);
            return;
        }
        _front.Transitions = [Fade(A.CrossFade)];
        var incoming = _front;
        Dispatcher.UIThread.Post(() => incoming.Opacity = 1, DispatcherPriority.Render);
        var outgoing = _back;
        DispatcherTimer.RunOnce(() =>
        {
            // Let the old picture go once the new one covers it (unless it came round again meanwhile).
            if (!ReferenceEquals(outgoing, _front)) { outgoing.Opacity = 0; Picture(outgoing, null); }
        }, A.CrossFade.Duration + TimeSpan.FromMilliseconds(50));
    }

    private Task<Bitmap?> Load(int slide)
    {
        Counts = Counts with { Loads = Counts.Loads + 1 };
        try { return _slides[slide % _slides.Count].Load(); }
        catch (Exception) { return Task.FromResult<Bitmap?>(null); }
    }

    private void Place(ArtTextPlace place)
    {
        TextPlace = place;
        bool left = place.Corner == ArtCorner.BottomLeft;
        _text.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        var align = left ? TextAlignment.Left : TextAlignment.Right;
        _clock.TextAlignment = align;
        _name.TextAlignment = align;
        double side = T.SafeArea.Horizontal + place.In;
        _text.Margin = left ? new Thickness(side, 0, 0, T.SafeArea.Vertical + place.Up) : new Thickness(0, 0, side, T.SafeArea.Vertical + place.Up);
    }

    private static void Shift(Border layer, double x)
    {
        if (layer.RenderTransform is TranslateTransform t) t.X = x;
        else layer.RenderTransform = new TranslateTransform(x, 0);
    }

    private static void Picture(Border layer, Bitmap? picture) => ((Image)layer.Child!).Source = picture;

    private static Border Layer() => new()
    {
        // Larger than the screen by the pan's zoom, centred, so the pan never shows an edge.
        Width = T.ReferenceWidth * A.PanZoom,
        Height = T.ReferenceHeight * A.PanZoom,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new Image { Stretch = Stretch.UniformToFill },
        RenderTransform = new TranslateTransform(),
        IsHitTestVisible = false,
    };

    private static TextBlock Text(string classes)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = T.Size.TopShelfTextWidth / 2 };
        foreach (var c in classes.Split(' ')) t.Classes.Add(c);
        return t;
    }

    private static DoubleTransition Fade(T.MotionToken token) =>
        new() { Property = OpacityProperty, Duration = token.Duration, Easing = CouchMotion.For(token) };
}

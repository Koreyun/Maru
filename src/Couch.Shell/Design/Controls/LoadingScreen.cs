using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Couch.Core.Design;
using L = Couch.Core.Design.LoadingLook;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// The loading screen, drawn the way the agent's curtain draws it (Couch.Core.Design.LoadingLook
/// holds the numbers both use, from the design tokens): the theme's base with a quiet light
/// behind the middle, the game's art frosted and dimmed like the top shelf's ambient backdrop
/// (<see cref="Art"/>, from Glass/BlurCache), its logo (<see cref="Logo"/>), the busy spinner in
/// the accent, and the wording in Inter at the Subtitle step, sentence case. Fully opaque.
/// It does not play the ambient tone itself; whoever shows it calls
/// ISoundPlayer.StartAmbient.
/// </summary>
public sealed class LoadingScreen : Control
{
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<LoadingScreen, string>(nameof(Text), "Loading");

    /// <summary>The game's frosted art (BlurCache, laid out for the whole screen:
    /// LoadingLook.ArtFrame), or null.</summary>
    public static readonly StyledProperty<IImage?> ArtProperty =
        AvaloniaProperty.Register<LoadingScreen, IImage?>(nameof(Art));

    /// <summary>The game's logo (one that reads on the dark, ArtworkImages.ReadsOnDark), or null.</summary>
    public static readonly StyledProperty<IImage?> LogoProperty =
        AvaloniaProperty.Register<LoadingScreen, IImage?>(nameof(Logo));

    /// <summary>One quiet line under the wording, for a moment (LoadingLook.DetailFade): a game's
    /// "Played 2 days ago"; null for none.</summary>
    public static readonly StyledProperty<string?> DetailProperty =
        AvaloniaProperty.Register<LoadingScreen, string?>(nameof(Detail));

    /// <summary>Something is loading: the spinner is drawn. Off for a screen that only says how things are.</summary>
    public static readonly StyledProperty<bool> BusyProperty =
        AvaloniaProperty.Register<LoadingScreen, bool>(nameof(Busy), true);

    /// <summary>Draw this moment (seconds) instead of animating: for screenshots and tests.</summary>
    public static readonly StyledProperty<double?> FrozenTimeProperty =
        AvaloniaProperty.Register<LoadingScreen, double?>(nameof(FrozenTime));

    /// <summary>Physical pixels per layout pixel for the backdrop; worked out from the window when
    /// not set.</summary>
    public static readonly StyledProperty<double?> BackdropScaleProperty =
        AvaloniaProperty.Register<LoadingScreen, double?>(nameof(BackdropScale));

    static LoadingScreen()
    {
        AffectsRender<LoadingScreen>(TextProperty, BusyProperty, DetailProperty, ArtProperty, LogoProperty, FrozenTimeProperty, BackdropScaleProperty);
    }

    public string Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public bool Busy { get => GetValue(BusyProperty); set => SetValue(BusyProperty, value); }
    public string? Detail { get => GetValue(DetailProperty); set => SetValue(DetailProperty, value); }
    public IImage? Art { get => GetValue(ArtProperty); set => SetValue(ArtProperty, value); }
    public IImage? Logo { get => GetValue(LogoProperty); set => SetValue(LogoProperty, value); }
    public double? FrozenTime { get => GetValue(FrozenTimeProperty); set => SetValue(FrozenTimeProperty, value); }
    public double? BackdropScale { get => GetValue(BackdropScaleProperty); set => SetValue(BackdropScaleProperty, value); }

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _shownAt, _textAt, _artAt;
    private bool _attached;
    private WriteableBitmap? _backdrop;
    private PixelSize _backdropSize;
    private T.ThemePalette? _backdropTheme;
    private Color _edge = DesignResources.ToColor(L.Ground);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _shownAt = _clock.Elapsed.TotalSeconds;
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Paused, no frame comes to fade new wording in: it is there at once.
        if (change.Property == TextProperty) _textAt = _paused ? double.NegativeInfinity : _clock.Elapsed.TotalSeconds;
        if (change.Property == ArtProperty) _artAt = _clock.Elapsed.TotalSeconds;
        if (change.Property == FrozenTimeProperty && change.GetNewValue<double?>() is null) RequestFrame();
    }

    private bool _asked, _paused;

    /// <summary>
    /// Nothing moves and no frame is asked for: the game is in front of it. It stays up behind the
    /// whole game (ShellStepsAsideForGames off), and drawing it took from the game all that time.
    /// </summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            if (!value) RequestFrame();
        }
    }

    /// <summary>It is asking for frames (tests).</summary>
    public bool Moving => _asked;

    private void RequestFrame()
    {
        if (_asked || !_attached || _paused || FrozenTime is not null || TopLevel.GetTopLevel(this) is not { } top) return;
        _asked = true;
        top.RequestAnimationFrame(_ =>
        {
            _asked = false;
            if (!_attached || _paused || FrozenTime is not null) return;
            if (IsEffectivelyVisible) InvalidateVisual();
            RequestFrame();
        });
    }

    private double AutoScale()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return 1;
        double zoom = this.TransformToVisual(top)?.M11 ?? 1;
        return top.RenderScaling * zoom;
    }

    private void EnsureBackdrop(double w, double h, T.ThemePalette theme)
    {
        double scale = BackdropScale ?? AutoScale();
        var size = new PixelSize(Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
        if (_backdrop is not null && size == _backdropSize && ReferenceEquals(theme, _backdropTheme)) return;
        _backdrop?.Dispose();
        var px = L.RenderBackdrop(size.Width, size.Height, theme);
        _edge = DesignResources.ToColor(L.AverageColor(px));
        var bmp = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            int row = size.Width * 4;
            if (fb.RowBytes == row) Marshal.Copy(px, 0, fb.Address, px.Length);
            else for (int y = 0; y < size.Height; y++) Marshal.Copy(px, y * row, fb.Address + y * fb.RowBytes, row);
        }
        _backdrop = bmp;
        _backdropSize = size;
        _backdropTheme = theme;
    }

    private static Color WithFade(DesignColor c, double fade) =>
        Color.FromArgb((byte)Math.Clamp((int)Math.Round(c.A * fade), 0, 255), c.R, c.G, c.B);

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        var theme = ShellTheme.Current;
        EnsureBackdrop(w, h, theme);
        var full = new Rect(0, 0, w, h);
        ctx.FillRectangle(new SolidColorBrush(_edge), full);
        if (_backdrop is not null)
            ctx.DrawImage(_backdrop, new Rect(0, 0, _backdropSize.Width, _backdropSize.Height), full);

        double t = FrozenTime ?? _clock.Elapsed.TotalSeconds;
        bool still = FrozenTime is not null;
        double fade = still ? 1 : L.ContentFade(t - _shownAt);

        // The game's frosted art, fading in over the ground (from when it arrived), under the shelf's
        // ambient dim.
        if (Art is { } art)
        {
            double artFade = still ? 1 : Math.Min(fade, L.ContentFade(t - _artAt));
            using (ctx.PushOpacity(artFade))
            {
                ctx.DrawImage(art, new Rect(art.Size), full);
                ctx.FillRectangle(new SolidColorBrush(DesignResources.ToColor(L.ArtScrimFor(theme))), full);
            }
        }

        // Maru's wordmark low on the screen (as the agent's curtain draws it).
        Wordmark.Draw(ctx, w / 2, h * MaruLook.LoadingWordmarkY, h * MaruLook.LoadingWordmarkOfHeight, MaruLook.LoadingWordmarkAlpha);

        var logo = Logo;
        var lay = L.Layout(w, h, logo?.Size.Width ?? 0, logo?.Size.Height ?? 0);
        if (logo is not null && lay.Logo.Width > 0)
            using (ctx.PushOpacity(fade))
                ctx.DrawImage(logo, new Rect(logo.Size), new Rect(lay.Logo.X, lay.Logo.Y, lay.Logo.Width, lay.Logo.Height));

        // The design system's spinner: a quiet track and the accent's arc going round.
        if (Busy) DrawSpinner(ctx, lay, theme, t, fade);

        // The wording, rising slightly into place, on one line inside the safe area.
        DrawWording(ctx, w, lay, t, still);
    }

    private static void DrawSpinner(DrawingContext ctx, LoadingLayout lay, T.ThemePalette theme, double t, double fade)
    {
        var centre = new Point(lay.CenterX, lay.SpinnerCenterY);
        double r = lay.SpinnerRadius;
        ctx.DrawEllipse(null, new Pen(new SolidColorBrush(WithFade(L.SpinnerTrack, fade)), lay.SpinnerStroke), centre, r, r);
        bool reduced = ShellAccessibility.Current.ReduceMotion;
        double angle = L.SpinnerAngle(t, reduced);
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(On(centre, r, angle), false);
            g.ArcTo(On(centre, r, angle + L.SpinnerArcDegrees), new Size(r, r), 0, false, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(new SolidColorBrush(WithFade(L.SpinnerArcFor(theme), fade)), lay.SpinnerStroke, lineCap: PenLineCap.Round), arc);
    }

    private void DrawWording(DrawingContext ctx, double w, LoadingLayout lay, double t, bool still)
    {
        bool reduced = ShellAccessibility.Current.ReduceMotion;
        double textFade = still ? 1 : L.TextFade(t, _shownAt, _textAt);
        string words = L.Wording(Text);
        if (words.Length > 0 && textFade > 0)
        {
            var face = new Typeface(CouchFonts.Family, FontStyle.Normal, (FontWeight)(int)L.TextStep.Weight);
            double left = T.SafeArea.Horizontal * lay.Scale;
            var text = new FormattedText(words, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, lay.TextSize,
                new SolidColorBrush(WithFade(L.TextColor, textFade)))
            {
                MaxTextWidth = Math.Max(1, w - 2 * left),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
            };
            // With reduced motion the wording only fades (LoadingLook.TextRiseFor).
            ctx.DrawText(text, new Point(left, lay.TextTop + (1 - textFade) * lay.TextRise * L.TextRiseFor(reduced) / L.TextRise));

            // The quiet line under it, for a moment (gone before the agent's curtain can take over).
            double detailFade = still ? 1 : L.DetailFade(t, _shownAt, _textAt);
            if (Detail is { Length: > 0 } detail && detailFade > 0)
            {
                var small = new Typeface(CouchFonts.Family, FontStyle.Normal, (FontWeight)(int)L.DetailStep.Weight);
                var line = new FormattedText(detail, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, small, L.DetailStep.Size * lay.Scale,
                    new SolidColorBrush(WithFade(L.DetailColor, detailFade)))
                {
                    MaxTextWidth = Math.Max(1, w - 2 * left),
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center,
                };
                ctx.DrawText(line, new Point(left, L.DetailTop(lay)));
            }
        }
    }

    private static Point On(Point c, double radius, double degrees)
    {
        double a = (degrees - 90) * Math.PI / 180;
        return new Point(c.X + radius * Math.Cos(a), c.Y + radius * Math.Sin(a));
    }
}

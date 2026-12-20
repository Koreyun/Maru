using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// How far something has played, 0 to 1: a thin pill with the accent filling the track.
/// Used on tiles (continue watching), episode rows and the player's transport bar. On the
/// player it can also show chapter starts (<see cref="Marks"/>: small gaps in the line, as
/// tvOS draws them, Size.ChapterMarkWidth) and the playhead (<see cref="ShowHead"/>: a dot of
/// Size.PlayheadSize in the primary text colour, while scrubbing or paused).
/// Look (brushes, height, radius) comes from its ControlTheme in Design/MediaControls.axaml.
/// </summary>
public class CouchProgressBar : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<CouchProgressBar, double>(nameof(Value));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<CouchProgressBar, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<CouchProgressBar, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> HeadProperty = AvaloniaProperty.Register<CouchProgressBar, IBrush?>(nameof(Head));
    public static readonly StyledProperty<bool> ShowHeadProperty = AvaloniaProperty.Register<CouchProgressBar, bool>(nameof(ShowHead));
    public static readonly StyledProperty<System.Collections.Generic.IReadOnlyList<double>?> MarksProperty =
        AvaloniaProperty.Register<CouchProgressBar, System.Collections.Generic.IReadOnlyList<double>?>(nameof(Marks));

    static CouchProgressBar() => AffectsRender<CouchProgressBar>(ValueProperty, TrackProperty, FillProperty, HeadProperty, ShowHeadProperty, MarksProperty);

    public IBrush? Head { get => GetValue(HeadProperty); set => SetValue(HeadProperty, value); }
    public bool ShowHead { get => GetValue(ShowHeadProperty); set => SetValue(ShowHeadProperty, value); }

    /// <summary>Chapter starts as fractions of the length (0 to 1, exclusive); null or empty draws one line.</summary>
    public System.Collections.Generic.IReadOnlyList<double>? Marks { get => GetValue(MarksProperty); set => SetValue(MarksProperty, value); }

    /// <summary>0 (nothing played) to 1 (the end). Values outside are clamped.</summary>
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    /// <summary>
    /// A new value eases there (the Progress motion: a download's tile, an install, a watched
    /// part coming back from the player) instead of jumping. Off for the player's own bar, which
    /// follows the film and a scrub at once. A bar not yet drawn starts at its value: a page
    /// never opens with its bars filling up. Reduced motion: no easing.
    /// </summary>
    public bool Eases { get; set; } = true;

    private double _shown = double.NaN, _from, _to;

    /// <summary>The value drawn now: on its way to <see cref="Value"/> while easing, else the value itself.</summary>
    public double ShownValue => double.IsNaN(_shown) ? Clamp(Value) : _shown;
    private TimeSpan? _start;
    private bool _drawn, _ticking;

    private static double Clamp(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 1);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ValueProperty) return;
        double to = Clamp(change.GetNewValue<double>());
        if (!Eases || !_drawn || CouchMotion.Reduced || double.IsNaN(_shown) || TopLevel.GetTopLevel(this) is not { } top)
        {
            _shown = to;
            _ticking = false;
            return;
        }
        _from = _shown;
        _to = to;
        _start = null;
        if (_ticking) return;
        _ticking = true;
        top.RequestAnimationFrame(Tick);
    }

    // One step of the ease: only while a value is on its way, never at rest.
    private void Tick(TimeSpan now)
    {
        if (!_ticking) return;
        _start ??= now;
        var token = CouchMotion.ProgressToken;
        double t = Math.Clamp((now - _start.Value).TotalMilliseconds / token.Milliseconds, 0, 1);
        _shown = _from + (_to - _from) * Couch.Core.Design.DesignTokens.Motion.Evaluate(token.Easing, t);
        InvalidateVisual();
        if (t < 1 && TopLevel.GetTopLevel(this) is { } top) top.RequestAnimationFrame(Tick);
        else { _shown = _to; _ticking = false; }
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        _drawn = true;
        double r = size.Height / 2;
        if (double.IsNaN(_shown) || !_ticking) _shown = Clamp(Value);
        double v = _shown;
        if (Marks is { Count: > 0 } marks)
        {
            // One pill per chapter, a small gap between them; the fill runs through them all.
            double gap = Couch.Core.Design.DesignTokens.Size.ChapterMarkWidth;
            double fillTo = size.Width * v;
            double start = 0;
            foreach (double m in System.Linq.Enumerable.Append(System.Linq.Enumerable.Order(marks), 1.0))
            {
                if (m <= 0 || m > 1) continue;
                double end = m >= 1 ? size.Width : size.Width * m - gap / 2;
                if (end - start >= size.Height)
                {
                    context.DrawRectangle(Track, null, new RoundedRect(new Rect(start, 0, end - start, size.Height), r));
                    if (fillTo > start)
                        context.DrawRectangle(Fill, null, new RoundedRect(new Rect(start, 0, Math.Max(size.Height, Math.Min(end, fillTo) - start), size.Height), r));
                }
                start = size.Width * m + gap / 2;
            }
        }
        else
        {
            context.DrawRectangle(Track, null, new RoundedRect(new Rect(size), r));
            // Never thinner than its own height, so a just-started film still shows a dot.
            if (v > 0) context.DrawRectangle(Fill, null, new RoundedRect(new Rect(0, 0, Math.Max(size.Height, size.Width * v), size.Height), r));
        }
        if (ShowHead)
        {
            double d = Couch.Core.Design.DesignTokens.Size.PlayheadSize;
            context.DrawEllipse(Head, null, new Point(size.Width * v, size.Height / 2), d / 2, d / 2);
        }
    }

}

/// <summary>
/// A film, show or episode tile: a <see cref="CouchTile"/> that also shows how far it has
/// been watched (<see cref="Progress"/>, hidden when null) and a "watched" mark.
/// </summary>
public class CouchMediaTile : CouchTile
{
    public static readonly StyledProperty<double?> ProgressProperty = AvaloniaProperty.Register<CouchMediaTile, double?>(nameof(Progress));
    public static readonly StyledProperty<bool> IsWatchedProperty = AvaloniaProperty.Register<CouchMediaTile, bool>(nameof(IsWatched));

    /// <summary>0 to 1 while part-watched; null hides the bar.</summary>
    public double? Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    public bool IsWatched { get => GetValue(IsWatchedProperty); set => SetValue(IsWatchedProperty, value); }

    public static readonly StyledProperty<bool> IsUpdatePendingProperty = AvaloniaProperty.Register<CouchMediaTile, bool>(nameof(IsUpdatePending));

    /// <summary>A game with an update waiting: the badge with IconDownload where the watched mark sits.</summary>
    public bool IsUpdatePending { get => GetValue(IsUpdatePendingProperty); set => SetValue(IsUpdatePendingProperty, value); }
}

/// <summary>
/// One episode in a season's list: its still, "3 · Title", a line of details, a short
/// overview, how far it has been watched and the "watched" mark. Lifts like a list row.
/// </summary>
public class CouchEpisodeRow : CouchPressable
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<CouchEpisodeRow, string?>(nameof(Title));
    public static readonly StyledProperty<string?> DetailsProperty = AvaloniaProperty.Register<CouchEpisodeRow, string?>(nameof(Details));
    public static readonly StyledProperty<string?> OverviewProperty = AvaloniaProperty.Register<CouchEpisodeRow, string?>(nameof(Overview));
    public static readonly StyledProperty<IImage?> SourceProperty = AvaloniaProperty.Register<CouchEpisodeRow, IImage?>(nameof(Source));
    public static readonly StyledProperty<double?> ProgressProperty = AvaloniaProperty.Register<CouchEpisodeRow, double?>(nameof(Progress));
    public static readonly StyledProperty<bool> IsWatchedProperty = AvaloniaProperty.Register<CouchEpisodeRow, bool>(nameof(IsWatched));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Details { get => GetValue(DetailsProperty); set => SetValue(DetailsProperty, value); }
    public string? Overview { get => GetValue(OverviewProperty); set => SetValue(OverviewProperty, value); }
    public IImage? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public double? Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public bool IsWatched { get => GetValue(IsWatchedProperty); set => SetValue(IsWatchedProperty, value); }

    public static readonly StyledProperty<bool> HidesSpoilersProperty = AvaloniaProperty.Register<CouchEpisodeRow, bool>(nameof(HidesSpoilers));

    /// <summary>
    /// Hide spoilers (HideSpoilers): the still is blurred (Material.SpoilerBlur) and the page leaves
    /// <see cref="Overview"/> empty, as Plex does for an episode not watched yet. Pseudo-class :spoiler.
    /// </summary>
    public bool HidesSpoilers { get => GetValue(HidesSpoilersProperty); set => SetValue(HidesSpoilersProperty, value); }

    private Image? _still;

    /// <summary>The still's blur while <see cref="HidesSpoilers"/>, else null (for tests).</summary>
    public IEffect? StillEffect => _still?.Effect;

    protected override void OnApplyTemplate(Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _still = e.NameScope.Find<Image>("PART_Still");
        ApplySpoiler();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HidesSpoilersProperty) ApplySpoiler();
    }

    private void ApplySpoiler()
    {
        PseudoClasses.Set(":spoiler", HidesSpoilers);
        if (_still is null) return;
        _still.Effect = HidesSpoilers ? new BlurEffect { Radius = Couch.Core.Design.DesignTokens.Material.SpoilerBlur } : null;
    }
}

/// <summary>Info: an empty state. Error: something stops the page. Busy: Couch is looking for something (a spinner instead of the icon).</summary>
public enum NoticeKind { Info, Error, Busy }

/// <summary>
/// A calm full-page message on glass: an icon, a title and a sentence, with optional actions
/// as Content. For empty states ("No media folders yet") and errors that stop a page
/// ("Video player not installed"). Kind Error tints the icon with the Error colour.
/// </summary>
public class CouchNotice : ContentControl
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<CouchNotice, string?>(nameof(Title));
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<CouchNotice, string?>(nameof(Text));
    public static readonly StyledProperty<NoticeKind> KindProperty = AvaloniaProperty.Register<CouchNotice, NoticeKind>(nameof(Kind));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public NoticeKind Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }

    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<CouchNotice, Geometry?>(nameof(Icon));

    /// <summary>The icon in the medallion (Info): what the page is missing; Maru's mark by default. Errors always show the alert.</summary>
    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    public CouchNotice() => SetKind(Kind);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KindProperty) SetKind(change.GetNewValue<NoticeKind>());
    }

    private void SetKind(NoticeKind kind)
    {
        PseudoClasses.Set(":error", kind == NoticeKind.Error);
        PseudoClasses.Set(":busy", kind == NoticeKind.Busy);
    }
}

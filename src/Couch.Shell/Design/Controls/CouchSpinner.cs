using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// The one busy indicator: a quiet ring (TextDisabled) with a brighter arc (Foreground,
/// TextPrimary by default) going round at the loading screen's inner speed. Used wherever Couch
/// is looking for something or waiting (a library scan, a media scan), always inside a notice
/// (<see cref="CouchNotice"/> with Kind Busy) so waiting looks the same on every screen. It only
/// asks for frames while it is on screen and visible; <see cref="Still"/> draws one fixed frame
/// (screenshots).
/// </summary>
public class CouchSpinner : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<CouchSpinner, IBrush?>(nameof(Foreground));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<CouchSpinner, IBrush?>(nameof(Track));
    public static readonly StyledProperty<bool> StillProperty = AvaloniaProperty.Register<CouchSpinner, bool>(nameof(Still));

    static CouchSpinner()
    {
        AffectsRender<CouchSpinner>(ForegroundProperty, TrackProperty);
    }

    public CouchSpinner()
    {
        Width = Height = T.Size.SpinnerSize;
        IsHitTestVisible = false;
    }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    /// <summary>One fixed frame, no animation (screenshots and the gallery's capture).</summary>
    public bool Still { get => GetValue(StillProperty); set => SetValue(StillProperty, value); }

    /// <summary>Where the arc starts, in degrees clockwise from the top.</summary>
    public double Angle { get; private set; }

    private TimeSpan? _last;
    private bool _ticking;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Tick();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty || change.Property == StillProperty) Tick();
    }

    private void Tick()
    {
        if (_ticking || Still || !IsVisible || TopLevel.GetTopLevel(this) is not { } top) return;
        _ticking = true;
        top.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan now)
    {
        _ticking = false;
        if (Still || !IsVisible || TopLevel.GetTopLevel(this) is null) { _last = null; return; }
        if (_last is { } last) Angle = (Angle + (now - last).TotalSeconds * ShellAccessibility.Current.SpinnerDegreesPerSecond) % 360;
        _last = now;
        InvalidateVisual();
        Tick();
    }

    public override void Render(DrawingContext context)
    {
        double stroke = T.Size.SpinnerStroke;
        double r = (Math.Min(Bounds.Width, Bounds.Height) - stroke) / 2;
        if (r <= 0) return;
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
        if (Track is { } track) context.DrawEllipse(null, new Pen(track, stroke), centre, r, r);
        if (Foreground is not { } fill) return;

        static Point On(Point c, double radius, double degrees)
        {
            double a = (degrees - 90) * Math.PI / 180;
            return new Point(c.X + radius * Math.Cos(a), c.Y + radius * Math.Sin(a));
        }
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(On(centre, r, Angle), false);
            g.ArcTo(On(centre, r, Angle + T.Size.SpinnerArcDegrees), new Size(r, r), 0, false, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(fill, stroke, lineCap: PenLineCap.Round), arc);
    }
}

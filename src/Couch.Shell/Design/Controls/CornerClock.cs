using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Couch.Core.Support;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// The time of day in Home's top-right corner, beside the pads, as the Xbox, PS5 and Google TV homes show
/// it, straight over the page's own ink like the tabs across from it; the time in Windows' short format, never with seconds
/// (<see cref="ClockWords.Time"/>). Not focusable. While <see cref="Running"/> it redraws at each
/// new minute, with one timer that exists only while the clock is on and in the window.
/// </summary>
public sealed class CornerClock : UserControl
{
    /// <summary>Marks the clock (tests and screenshots find it by this).</summary>
    public const string ClockTag = "home-clock";

    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
    private DispatcherTimer? _timer;

    public CornerClock()
    {
        _time.Classes.Add("corner-clock");
        _time.Classes.Add("numeric");
        Content = _time;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;
        Focusable = false;
        IsHitTestVisible = false;
        Tag = ClockTag;
    }

    /// <summary>The time of day it shows (local); tests and screenshots give their own.</summary>
    public Func<DateTime> LocalClock { get; set; } = () => DateTime.Now;

    /// <summary>The time as shown ("9:42 PM").</summary>
    public string Shown => _time.Text ?? "";

    /// <summary>The minute timer is running (the clock is on and in the window).</summary>
    public bool Running => _timer is not null;

    /// <summary>Reads the clock again and shows it.</summary>
    public void Show() => _time.Text = ClockWords.Time(LocalClock());

    /// <summary>Shows the time and keeps it moving at each new minute until <see cref="Stop"/>.</summary>
    public void Start()
    {
        Show();
        if (_timer is not null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ClockWords.UntilNextMinute(LocalClock()) };
        _timer.Tick += (_, _) =>
        {
            Show();
            if (_timer is { } t) t.Interval = ClockWords.UntilNextMinute(LocalClock());
        };
        _timer.Start();
    }

    /// <summary>No timer while the clock is off or Home is away.</summary>
    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Stop();
        base.OnDetachedFromVisualTree(e);
    }
}

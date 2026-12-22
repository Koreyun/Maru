using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Shell.Design.Controls;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// The top right of Home and Games, across from the tabs: the pads' batteries in words, then the
/// time (setting HomeShowsClock). Follows every pad change while it is on screen; the clock's
/// minute timer runs only then, and never in a screenshot.
/// </summary>
public sealed class StatusCorner : StackPanel
{
    private readonly bool _capture;
    private readonly ILogger _log;
    private bool _asked;

    public StatusCorner(bool capture, ILogger log)
    {
        _capture = capture;
        _log = log;
        Orientation = Orientation.Horizontal;
        Spacing = T.Space.L;
        HorizontalAlignment = HorizontalAlignment.Right;
        Children.Add(Pads);
        Children.Add(Clock);
        KeptPage.Follow(this, OnScreen);
    }

    /// <summary>The pads' batteries.</summary>
    public StackPanel Pads { get; } = PadStatusView.Corner(ShellPads.Current);

    public CornerClock Clock { get; } = new() { IsVisible = false };

    /// <summary>
    /// The HomeShowsClock setting for this page; null (the shell's own) reads the settings each time
    /// the page is shown, so a change in Settings shows on the way back. Screenshots and tests set it.
    /// </summary>
    public bool? ShowsClock { get; set; }

    private void OnScreen(bool on)
    {
        ShellPads.Changed -= ShowPads;
        if (!on)
        {
            Clock.Stop();
            // On a page made ready before it is opened: the clock has its place in the layout already.
            if (!_asked && TopLevel.GetTopLevel(this) is not null && (Clock.IsVisible = ClockWanted())) Clock.Show();
            return;
        }
        ShellPads.Changed += ShowPads;
        ShowPads();
        Clock.IsVisible = ClockWanted();
        if (!Clock.IsVisible) Clock.Stop();
        else if (_capture) Clock.Show();
        else Clock.Start();
    }

    private void ShowPads() => PadStatusView.Fill(Pads, ShellPads.Current);

    /// <summary>The setting as it is now: the page's own, else the shell's settings (off when they cannot be read).</summary>
    private bool ClockWanted()
    {
        _asked = true;
        if (ShowsClock is { } own) return own;
        if (ShellHost.Current is not { } host) return false;
        try { return global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host).Store.Load().HomeShowsClock; }
        catch (Exception ex)
        {
            _log.Warning("shell: could not read HomeShowsClock, the clock stays off: {Message}", ex.Message);
            return false;
        }
    }
}

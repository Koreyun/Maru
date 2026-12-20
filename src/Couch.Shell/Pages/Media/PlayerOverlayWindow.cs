using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Couch.Shell.Design;
using Couch.Shell.Host;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// The player's overlay over mpv's video. Video is a native child window, which is always on
/// top of anything Avalonia draws in the same window, so the overlay is its own transparent,
/// borderless window owned by the shell window and
/// covering it exactly. It is shown without activation and hands activation straight back if
/// it ever gets it, so the shell window keeps the keyboard and the controller. When nothing is on
/// screen it hides after the Close motion, so
/// the video is the only thing being composited.
/// </summary>
public sealed class PlayerOverlayWindow : Window
{
    private readonly Window _owner;
    private readonly PlayerOverlayView _view;
    private DispatcherTimer? _hideTimer;

    public PlayerOverlayWindow(Window owner, PlayerOverlayView view)
    {
        _owner = owner;
        _view = view;
        Title = $"{Couch.Core.Brand.AppName} player overlay";
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        Topmost = false;
        Focusable = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        Styles.Add(FocusVisual.NoFocusRings());
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = view };
        Activated += (_, _) => _owner.Activate();
        view.ContentChanged += Update;
    }

    /// <summary>Over the owner, if there is anything to show.</summary>
    public void Attach() => Update();

    private void Update()
    {
        if (_view.HasContent)
        {
            _hideTimer?.Stop();
            if (!IsVisible)
            {
                // Over the owner's client area.
                Position = _owner.PointToScreen(new Avalonia.Point(0, 0));

                Width = _owner.ClientSize.Width;
                Height = _owner.ClientSize.Height;
                Show(_owner);
            }
        }
        else if (IsVisible && _hideTimer is not { IsEnabled: true })
        {
            // Let the fade (Close motion) finish first.
            _hideTimer = new DispatcherTimer(CouchMotion.OpenTime, DispatcherPriority.Background, (_, _) =>
            {
                _hideTimer?.Stop();
                if (!_view.HasContent) Hide();
            });
            _hideTimer.Start();
        }
    }

    public void Detach()
    {
        _view.ContentChanged -= Update;
        _hideTimer?.Stop();
        Close();
    }
}

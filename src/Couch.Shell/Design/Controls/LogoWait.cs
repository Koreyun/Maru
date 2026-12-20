using System;
using Avalonia.Media;
using Avalonia.Threading;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// Waiting for a title's logo: its typed name stays hidden until the logo is there, so the words
/// never flash before it. With no logo after all (none could be read), or none within
/// <see cref="T.Motion.LogoHold"/> (a slow first download), the words show, and then stay: a logo
/// later than that is kept for next time, never swapped in under the reader.
/// </summary>
public sealed class LogoWait
{
    private int _request;
    private IDisposable? _timer;

    /// <summary>Starts waiting (any wait before it is over). The action returned takes the logo, or null for none.</summary>
    public Action<IImage?> Start(Action<IImage> logo, Action words)
    {
        Stop();
        int request = _request;
        _timer = DispatcherTimer.RunOnce(() =>
        {
            if (request != _request) return;
            Stop();
            words();
        }, T.Motion.LogoHold);
        return img =>
        {
            if (request != _request) return;
            Stop();
            if (img is null) words(); else logo(img);
        };
    }

    /// <summary>Nothing is waited for any more: what comes late is ignored.</summary>
    public void Stop()
    {
        _request++;
        _timer?.Dispose();
        _timer = null;
    }
}

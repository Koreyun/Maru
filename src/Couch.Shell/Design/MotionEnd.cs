using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Couch.Shell.Design;

/// <summary>
/// Takes something away once its closing motion has really ended. A timer of the motion's own length is
/// always early: the motion starts with the next frame drawn, and a slow first frame holds it, so the
/// last frames were cut off and the dim or the panel went in one step. This waits out the length, then
/// looks at each frame until <c>ended</c>, or at most as long again (nothing is ever left on the screen).
/// </summary>
public static class MotionEnd
{
    /// <param name="on">Where it is shown (its window's frames are followed).</param>
    /// <param name="ended">Whether the motion is over, asked before each frame.</param>
    public static IDisposable Then(Visual on, TimeSpan length, Func<bool> ended, Action gone)
    {
        var wait = new Wait(on, length, ended, gone);
        wait.Start();
        return wait;
    }

    private sealed class Wait(Visual on, TimeSpan length, Func<bool> ended, Action gone) : IDisposable
    {
        private readonly long _from = System.Diagnostics.Stopwatch.GetTimestamp();
        private IDisposable? _timer;
        private bool _done;

        public void Start() => _timer = DispatcherTimer.RunOnce(Look, length);

        private void Look()
        {
            if (_done) return;
            if (ended() || TopLevel.GetTopLevel(on) is not { } top || System.Diagnostics.Stopwatch.GetElapsedTime(_from) > 2 * length)
            {
                Dispose();
                gone();
                return;
            }
            // The window may draw nothing more (hidden, closing): the timer is the way out then.
            _timer?.Dispose();
            _timer = DispatcherTimer.RunOnce(Look, length);
            top.RequestAnimationFrame(_ => Look());
        }

        public void Dispose()
        {
            _done = true;
            _timer?.Dispose();
        }
    }
}

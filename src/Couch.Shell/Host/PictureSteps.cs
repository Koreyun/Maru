using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Couch.Shell.Host;

/// <summary>
/// Decoded pictures reach the screen a few a frame (setting ShellStageRowTiles, with
/// <see cref="StagedTiles"/>). A tab opened for the first time had a dozen covers decoded at about
/// the same moment, and the frame that first drew them sent them all to the graphics card: 40 to
/// 47 ms at 4K, where the same page took 9 the second time. In the order they were decoded; each
/// cover already fades in over its placeholder, so nothing moves. Interface thread only.
/// </summary>
public static class PictureSteps
{
    /// <summary>The most a frame takes: two covers at the TV's size (about 3 ms each to send, and the TV draws 120 frames a second). A larger picture goes alone.</summary>
    public const long BytesPerFrame = 2L * 1024 * 1024;

    /// <summary>With no frames drawn for this long (the window hidden), the pictures go to their places anyway.</summary>
    public static readonly TimeSpan NoFrames = TimeSpan.FromMilliseconds(500);

    private static readonly Queue<(long Bytes, Action Set, Func<bool>? Wanted)> _waiting = new();
    private static TopLevel? _top;
    private static int _turn; // counts frames and flushes, so a late fallback does nothing

    /// <summary>The window whose frames are counted; null (tests, screenshots, the desk): every picture at once.</summary>
    public static void UseFrames(TopLevel? top)
    {
        Flush();
        _top = top;
    }

    /// <summary>Pictures still to be handed over (tests).</summary>
    public static int Waiting => _waiting.Count;

    /// <summary>Runs <paramref name="set"/> with the picture in this frame's share, or a later one's.</summary>
    /// <param name="wanted">False once the picture has nowhere to go (its cover scrolled away): it then takes nobody's share.</param>
    public static void Give(IImage? picture, Action set, Func<bool>? wanted = null)
    {
        if (_top is null || !StagedTiles.Enabled || picture is not Bitmap bmp) { set(); return; }
        _waiting.Enqueue((bmp.PixelSize.Width * 4L * bmp.PixelSize.Height, set, wanted));
        if (_waiting.Count == 1) AskForFrame();
    }

    private static void AskForFrame()
    {
        int turn = ++_turn;
        _top!.RequestAnimationFrame(_ => { if (turn == _turn) OneFrame(); });
        DispatcherTimer.RunOnce(() => { if (turn == _turn) Flush(); }, NoFrames);
    }

    /// <summary>One frame's share.</summary>
    internal static void OneFrame()
    {
        long sent = 0;
        while (_waiting.Count > 0)
        {
            if (_waiting.Peek().Wanted?.Invoke() == false) { _waiting.Dequeue(); continue; }
            if (sent > 0 && sent + _waiting.Peek().Bytes > BytesPerFrame) break;
            var (bytes, set, _) = _waiting.Dequeue();
            sent += Math.Max(1, bytes);
            set();
        }
        if (_waiting.Count > 0) AskForFrame();
        else _turn++;
    }

    private static void Flush()
    {
        _turn++;
        while (_waiting.TryDequeue(out var next)) next.Set();
    }
}

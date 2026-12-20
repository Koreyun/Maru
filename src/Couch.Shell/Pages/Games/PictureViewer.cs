using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// A game's pictures full screen: your captures or the
/// store's screenshots, one at a time over the base colour, whole (never cropped), with Left and
/// Right to the one before and after (a bump at either end) and B back to the page, focus where it
/// was. The next picture cross-fades in once decoded (ArtworkChange), so a press never shows a
/// blank screen; under reduced motion it simply swaps. A line at the bottom says which one of how
/// many, and when it was taken for your own (the time read with the list, off the interface thread). Pictures are decoded at the screen's size, one at a time.
/// </summary>
public sealed class PictureViewer : UserControl, INavActionHandler, IButtonHints
{
    private readonly IReadOnlyList<string> _pictures;
    private readonly ArtworkImages _images;
    private readonly Func<string, DateTime?>? _taken;
    private readonly Image[] _layers = [new(), new()];
    private readonly TextBlock _where = Ui.Text("", "caption secondary");
    private int _front;
    private int _asked;

    public PictureViewer(IReadOnlyList<string> pictures, int start, ArtworkImages images, Func<string, DateTime?>? taken = null)
    {
        _pictures = pictures;
        _images = images;
        _taken = taken;
        Index = Math.Clamp(start, 0, Math.Max(0, pictures.Count - 1));
        Focusable = true;
        var stage = new Panel { Background = ScreenCanvas.Resource<IBrush>("BgBase") };
        foreach (var layer in _layers)
        {
            Couch.Shell.Design.PagePicture.Smooth(layer).Stretch = Stretch.Uniform;
            layer.Opacity = 0;
            if (!CouchMotion.Reduced) layer.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.Token(T.Motion.ArtworkChange).Duration, Easing = CouchMotion.For(T.Motion.ArtworkChange) }];
            stage.Children.Add(layer);
        }
        // The line sits on a soft fade of the base colour at the foot, inside the safe area, clear
        // of the hint bar; the picture above it is never covered by anything solid.
        var foot = new Border
        {
            Background = ScreenCanvas.Resource<IBrush>("PictureFootFade"),
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Padding = new Thickness(T.SafeArea.Horizontal, T.Space.Huge, T.SafeArea.Horizontal, T.Size.HintBarReserve),
            Child = _where,
        };
        stage.Children.Add(foot);
        Content = ScreenCanvas.Wrap(stage);
        Show(Index);
    }

    /// <summary>Which picture is on screen.</summary>
    public int Index { get; private set; }

    /// <summary>The line at the foot: "3 of 12 · 14 November" (yours), "3 of 8" (the store's).</summary>
    public string Where => _where.Text ?? "";

    public bool HandleAction(NavAction action)
    {
        switch (action)
        {
            case NavAction.Left or NavAction.Right:
                int to = Index + (action == NavAction.Right ? 1 : -1);
                if (to < 0 || to >= _pictures.Count) { CouchSounds.Player.Play(Couch.Core.Design.UiSound.Bump); return true; }
                CouchSounds.Player.Play(Couch.Core.Design.UiSound.Move);
                Show(to);
                return true;
            case NavAction.Up or NavAction.Down or NavAction.Activate or NavAction.PageUp or NavAction.PageDown:
                return true; // nothing else to go to; A is not "close" (B is), so a stray press changes nothing
            default:
                return false; // B closes (the frame's rule for overlays)
        }
    }

    public IReadOnlyList<ButtonHint>? Hints(InputElement? focused) => [new(HintButton.B, "Close")];

    private void Show(int index)
    {
        Index = index;
        string path = _pictures[index];
        _where.Text = Line(index, _pictures.Count, _taken?.Invoke(path));
        int ask = ++_asked;
        _images.LoadInto(path, T.ReferenceWidth, bmp =>
        {
            if (ask != _asked) return; // a later press asked for another
            int back = 1 - _front;
            _layers[back].Source = bmp;
            _layers[back].Opacity = 1;
            _layers[_front].Opacity = 0;
            _front = back;
        });
    }

    /// <summary>"3 of 12 · 14 November", or "3 of 12" without a date.</summary>
    public static string Line(int index, int count, DateTime? taken) =>
        $"{index + 1} of {count}" + (taken is { } t ? " · " + GameText.LastPlayed(t, DateTime.UtcNow) : "");

    /// <summary>Opens it over the page <paramref name="from"/> is on; B closes it and focus goes back to what opened it.</summary>
    public static bool Open(Control from, IReadOnlyList<string> pictures, int start, ArtworkImages images, Func<string, DateTime?>? taken = null)
    {
        if (pictures.Count == 0 || Sheets.FrameOf(from) is not { } frame) return false;
        var viewer = new PictureViewer(pictures, start, images, taken);
        frame.OpenOverlay(viewer, viewer);
        return true;
    }
}

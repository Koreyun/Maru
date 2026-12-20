using Avalonia;
using Avalonia.Controls;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// Holds the video's window (<see cref="VideoSurface"/>) at the page's full size, either in place
/// (<see cref="OnStage"/>) or just past the page's right edge, where Windows clips the native
/// window away. Off stage the window is never seen, but it keeps its real size, so mpv's picture
/// is ready at the right size the moment it moves in.
///
/// Why not IsVisible: a NativeControlHost that has
/// never been shown was never laid out, so Avalonia parks its window at 1 x 1 pixel; mpv's swap
/// chain followed, and when the film started and the window grew to the screen, its one pixel
/// was stretched over the whole screen for 20 to 130 ms until mpv drew at the new size: a white
/// (or grey) flash at every film. A workaround behind the setting PlayerVideoReadyAtFullSize;
/// off, the page hides the window with IsVisible as before.
/// </summary>
public sealed class VideoStage : Panel
{
    public static readonly StyledProperty<bool> OnStageProperty = AvaloniaProperty.Register<VideoStage, bool>(nameof(OnStage));

    static VideoStage() => AffectsArrange<VideoStage>(OnStageProperty);

    /// <summary>True: the video's window in place over the page; false: just past its right edge, at the same size.</summary>
    public bool OnStage
    {
        get => GetValue(OnStageProperty);
        set => SetValue(OnStageProperty, value);
    }

    /// <summary>Where a child goes: in place, or one page width (and a little more) to the right.</summary>
    public static Rect Place(Size size, bool onStage) =>
        new(onStage ? 0 : size.Width + OffStageGap, 0, size.Width, size.Height);

    /// <summary>Space between the page's edge and the window off stage, so no rounding ever brings a pixel of it in.</summary>
    public const double OffStageGap = 64;

    protected override Size ArrangeOverride(Size finalSize)
    {
        var rect = Place(finalSize, OnStage);
        foreach (var child in Children) child.Arrange(rect);
        return finalSize;
    }
}

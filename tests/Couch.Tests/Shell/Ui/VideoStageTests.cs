using Avalonia;
using Avalonia.Controls;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Seen full screen on the desk (2026-11-17): the video's window, hidden until the film plays,
/// was never laid out, so Avalonia kept it (and mpv's picture) at 1 x 1 pixel, and as the film
/// started that pixel was stretched over the screen: a white flash. The stage keeps the window
/// at the page's full size out of sight, then moves it in.
/// </summary>
public sealed class VideoStageTests
{
    [Fact]
    public void The_workaround_is_a_setting_on_by_default()
    {
        Assert.True(new Couch.Core.Settings.CouchSettings().PlayerVideoReadyAtFullSize);
        Assert.True(PlayerPreferences.Default.VideoReadyAtFullSize);
        var d = Couch.Core.Settings.SettingsCatalog.All.Single(x => x.Name == nameof(Couch.Core.Settings.CouchSettings.PlayerVideoReadyAtFullSize));
        Assert.True(d.Info.Workaround);
    }

    [Fact]
    public void Off_stage_the_window_keeps_the_full_size_past_the_right_edge()
    {
        var size = new Size(2560, 1440);
        var off = VideoStage.Place(size, onStage: false);
        Assert.Equal(size, off.Size);
        Assert.True(off.X >= size.Width + 1, "nothing of it may be inside the page");
        Assert.Equal(new Rect(0, 0, 2560, 1440), VideoStage.Place(size, onStage: true));
    }

    [Fact]
    public void The_video_is_laid_out_at_full_size_before_it_is_shown_and_moves_in_without_resizing() => Headless.Run(() =>
    {
        var video = new VideoSurface();
        var stage = new VideoStage { Children = { video } };
        var window = new Window { Width = 1920, Height = 1080, Content = new Panel { Children = { stage } } };
        window.Show();
        Headless.Settle();
        Assert.Equal(new Rect(1920 + VideoStage.OffStageGap, 0, 1920, 1080), video.Bounds);

        stage.OnStage = true;
        Headless.Settle();
        Assert.Equal(new Rect(0, 0, 1920, 1080), video.Bounds);

        stage.OnStage = false;
        Headless.Settle();
        Assert.Equal(1920, video.Bounds.Width);
        Assert.True(video.Bounds.X > 1920);
        window.Close();
    });
}

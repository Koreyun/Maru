using System.Threading.Tasks;
using Couch.Core.QuickMenu;
using Couch.Shell.QuickMenu;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Closing the quick menu leaves its panel as it was (the window hides; the next open makes a new
/// model and panel), so the close no longer reads the sound devices for a menu nobody sees.
/// </summary>
public class QuickMenuCloseTests
{
    [Fact]
    public void A_close_does_not_build_the_rows_again_nor_read_the_sound_devices() => Headless.Run(() =>
    {
        int devices = 0, current = 0;
        var model = new QuickMenuModel(new VolumeControl(new FixedVolume(), Serilog.Core.Logger.None), NoRunningGame.Instance,
            () => Task.FromResult(true), Serilog.Core.Logger.None,
            sound: new SoundOutputChoice(() => { devices++; return SampleQuickMenu.SampleDevices; }, () => { current++; return "{tv}"; }, _ => true));
        model.Open("test");
        var panel = new QuickMenuPanel(model);
        var rows = panel.Pressables.ToList();
        Assert.NotEmpty(rows);
        Assert.True(devices > 0 && current > 0, "the Sound row shows the device in use");
        int devicesBefore = devices, currentBefore = current;

        model.Close("test");

        Assert.Equal(devicesBefore, devices);
        Assert.Equal(currentBefore, current);
        Assert.Equal(rows, panel.Pressables);
    });

    [Fact]
    public void Open_views_are_still_built_on_every_change() => Headless.Run(() =>
    {
        var model = SampleQuickMenu.Model("Ember", sound: true);
        var panel = new QuickMenuPanel(model);
        var sound = panel.Pressables.ToList();
        model.Back(); // from Sound back to the menu
        Assert.Equal(QuickMenuView.Menu, model.View);
        Assert.NotEqual(sound, panel.Pressables);
        Assert.NotEmpty(panel.Pressables);
    });

    private sealed class FixedVolume : ISystemVolume
    {
        public VolumeLevel? Read() => new(0.5f, false);
        public void SetLevel(float scalar) { }
        public void SetMuted(bool muted) { }
    }
}

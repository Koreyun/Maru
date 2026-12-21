using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using Couch.Shell.Pages.Settings;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Shell.Settings;

/// <summary>A media folder is never removed by a press alone: A (or X, Remove) asks first, with Cancel focused.</summary>
public class ListRemoveTests
{
    [Fact]
    public void Removing_a_folder_asks_first_and_cancel_keeps_it() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var store = new MemorySettingsStore(SettingsCatalog.With(new CouchSettings(), "MediaFolders", new[] { @"D:\Films", @"E:\Shows" }));
        var ctx = new SettingsContext { Store = store, Capture = true, Confirm = (t, b, c, a) => ui.Frame.Ask(t, b, c, a) };
        var vm = new SettingsViewModel(store);
        var page = new ListEditPage(ctx, vm, "MediaFolders");
        ui.Show(page, "settings/list");
        ui.Press(NavAction.Down);                       // from Add to the first folder
        Assert.Equal("Remove", Couch.Shell.Host.HintText.GetActivate((Avalonia.Controls.Control)ui.Focused!));

        ui.Press(NavAction.Activate);                   // asks
        Assert.True(ui.Frame.HasOverlay);
        Assert.Equal("Cancel", ((CouchButton)ui.Focused!).Content);
        ui.Press(NavAction.Back);                       // B is Cancel
        Assert.False(ui.Frame.HasOverlay);
        Assert.Equal(2, ((string[])vm.Item("MediaFolders").Value!).Length);

        ui.Press(NavAction.Activate);
        ui.Press(NavAction.Right);                      // Remove, the second choice
        ui.Press(NavAction.Activate);
        Assert.False(ui.Frame.HasOverlay);
        Assert.Single((string[])vm.Item("MediaFolders").Value!);
    });
}

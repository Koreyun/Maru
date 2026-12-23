using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Input;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using Couch.Shell.Pages.Settings;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Shell.Settings;

/// <summary>Choosing controller buttons in Settings: pressed on the controller, or one of the usual ones.</summary>
public class PadComboPageTests
{
    private static GamepadState Pad(GamepadButtons b) => new(true, b, 0, 0);

    private static (PadComboPage Page, SettingsViewModel Vm, List<string> Said) Open(ShellUi ui, string name)
    {
        List<string> said = [];
        var ctx = new SettingsContext { Store = new MemorySettingsStore(), Toast = (t, _) => said.Add(t) };
        var vm = new SettingsViewModel(ctx.Store);
        var page = new PadComboPage(ctx, vm, name);
        ui.Frame.Push(new Border { Child = new Button { Content = "Settings" } });
        ui.Frame.Push(page);
        Headless.Settle();
        return (page, vm, said);
    }

    private static CouchListRow Row(PadComboPage page, string title) => page.GetVisualDescendants().OfType<CouchListRow>().First(r => r.Title == title);

    private static void Press(CouchListRow row) => row.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public void Buttons_pressed_on_the_controller_are_saved() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var (page, vm, _) = Open(ui, nameof(CouchSettings.DeskButtons));
        Press(Row(page, PadComboPage.RecordTitle));
        Assert.True(PadCapture.Active);
        var row = Row(page, PadComboPage.ListeningTitle);
        foreach (var b in new[] { GamepadButtons.A, GamepadButtons.None, GamepadButtons.LeftThumb, GamepadButtons.LeftThumb | GamepadButtons.RightThumb })
            PadCapture.Reader!(Pad(b));
        Assert.Equal("LS + RS", row.Value);
        PadCapture.Reader!(Pad(GamepadButtons.None));
        Assert.False(PadCapture.Active);
        Assert.Equal("LS+RS", vm.Item(nameof(CouchSettings.DeskButtons)).Value);
        Assert.Equal("LS + RS", Row(page, PadComboPage.RecordTitle).Value);
    });

    [Fact]
    public void One_ordinary_button_is_refused_and_says_why() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var (page, vm, said) = Open(ui, nameof(CouchSettings.CouchButtons));
        Press(Row(page, PadComboPage.RecordTitle));
        foreach (var b in new[] { GamepadButtons.None, GamepadButtons.A, GamepadButtons.None }) PadCapture.Reader!(Pad(b));
        Assert.Equal("View+Menu", vm.Item(nameof(CouchSettings.CouchButtons)).Value);
        Assert.Contains("One button is not enough", Assert.Single(said));
    });

    [Fact]
    public void The_Xbox_button_and_off_are_a_press_away() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var (page, vm, _) = Open(ui, nameof(CouchSettings.DeskButtons));
        Press(Row(page, "The Xbox button (PS, Home)"));
        Assert.Equal("Xbox", vm.Item(nameof(CouchSettings.DeskButtons)).Value);
        Press(Row(page, "Off"));
        Assert.Equal("", vm.Item(nameof(CouchSettings.DeskButtons)).Value);
    });

    [Fact]
    public void Leaving_the_page_gives_the_controller_back() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var (page, _, _) = Open(ui, nameof(CouchSettings.CouchButtons));
        Press(Row(page, PadComboPage.RecordTitle));
        Assert.NotNull(PadCapture.For(ui.Frame.CurrentPage));
        ui.Frame.GoBack();
        Assert.Null(PadCapture.For(ui.Frame.CurrentPage));
        Assert.False(PadCapture.Active);
    });
}

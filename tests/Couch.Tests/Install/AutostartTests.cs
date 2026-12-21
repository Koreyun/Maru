using Couch.Core.Install;
using Couch.Core.Settings;
using Couch.Shell.Desk;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Settings;
using Couch.Shell.Pages.Setup;
using Couch.Tests.Shell.Ui;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Couch.Tests.Install;

/// <summary>Start with Windows, over a Run key in memory: no test touches this PC's registry.</summary>
public class AutostartTests
{
    private const string Agent = @"C:\Users\test\AppData\Local\MaruApp\current\maru-agent.exe";
    private const string Command = @"conhost.exe --headless ""C:\Users\test\AppData\Local\MaruApp\current\maru-agent.exe"" tray --live";

    internal sealed class FakeEntries : IStartupEntries
    {
        public Dictionary<string, string> Run { get; } = new();
        public HashSet<string> SwitchedOff { get; } = [];
        public Exception? Fails { get; set; }
        public string? Get(string name) => Run.GetValueOrDefault(name);
        public bool IsSwitchedOff(string name) => SwitchedOff.Contains(name);
        public void Set(string name, string command) { if (Fails is { } e) throw e; Run[name] = command; SwitchedOff.Remove(name); }
        public void Remove(string name) { if (Fails is { } e) throw e; Run.Remove(name); SwitchedOff.Remove(name); }
    }

    private static Autostart Over(FakeEntries entries, params string[] files) =>
        new(entries, Agent, f => f == Agent || files.Contains(f), Serilog.Core.Logger.None);

    [Fact]
    public void On_registers_the_tray_of_the_installed_Maru_and_off_removes_the_entry()
    {
        var run = new FakeEntries();
        var a = Over(run);
        Assert.False(a.IsOn);
        Assert.Null(a.Switch(true));
        Assert.Equal(Command, Assert.Single(run.Run, e => e.Key == "Maru").Value);
        Assert.True(a.IsOn);
        Assert.Null(a.Switch(false));
        Assert.Empty(run.Run);
        Assert.False(a.IsOn);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_entry_from_before_the_rename_goes_either_way(bool on)
    {
        var run = new FakeEntries { Run = { ["Couch"] = Command } };
        Over(run).Switch(on);
        Assert.DoesNotContain("Couch", run.Run.Keys);
        Assert.Equal(on, run.Run.ContainsKey("Maru"));
    }

    [Fact]
    public void Switched_off_in_Task_Manager_is_off_and_switching_on_undoes_that()
    {
        var run = new FakeEntries { Run = { ["Maru"] = Command }, SwitchedOff = { "Maru" } };
        var a = Over(run);
        Assert.False(a.IsOn);
        a.Switch(true);
        Assert.True(a.IsOn);
    }

    [Fact]
    public void An_entry_for_a_copy_that_is_gone_starts_nothing_so_it_is_off()
    {
        var run = new FakeEntries { Run = { ["Maru"] = @"conhost.exe --headless ""D:\old\maru-agent.exe"" tray --live" } };
        Assert.False(Over(run).IsOn);
        Assert.True(Over(run, @"D:\old\maru-agent.exe").IsOn);
        Over(run).Switch(true);
        Assert.Equal(Command, run.Run["Maru"]);
    }

    [Fact]
    public void What_Windows_refuses_is_said_and_the_switch_stays_as_it_is()
    {
        var run = new FakeEntries { Fails = new UnauthorizedAccessException("0x80070005") };
        var a = Over(run);
        string? problem = a.Switch(true);
        Assert.NotNull(problem);
        Assert.DoesNotContain("0x8", problem);
        Assert.False(a.IsOn);
    }

    [Fact]
    public void The_installed_agent_is_found_beside_this_program_or_in_the_usual_place_never_in_a_build_folder()
    {
        const string local = @"C:\Users\test\AppData\Local";
        string? Find(string here, params string[] files) => Autostart.InstalledAgent(here, local, files.Contains);
        Assert.Equal(@"E:\Apps\Maru\current\maru-agent.exe",
            Find(@"E:\Apps\Maru\current\", @"E:\Apps\Maru\current\maru-agent.exe", @"E:\Apps\Maru\Update.exe"));
        Assert.Equal(Agent, Find(@"D:\src\bin\Debug\", @"D:\src\bin\Debug\maru-agent.exe", Agent, local + @"\MaruApp\Update.exe"));
        Assert.Null(Find(@"D:\src\bin\Debug\", @"D:\src\bin\Debug\maru-agent.exe"));
    }

    // ---- setup ----

    private static SetupPage Setup(FakeEntries run, out MemorySettingsStore store)
    {
        store = new MemorySettingsStore();
        return new SetupPage(new SettingsContext { Store = store, Probe = () => new SimulatedSetupProbe(newPc: true), Autostart = Over(run) });
    }

    private static CouchToggleRow Switch(Control page) =>
        page.GetVisualDescendants().OfType<CouchToggleRow>().Single(r => r.Title == Autostart.Title);

    [Fact]
    public void Setup_offers_it_off_and_only_Save_registers_it() => Headless.Run(() =>
    {
        var run = new FakeEntries();
        using var ui = new ShellUi();
        var page = (SetupPage)ui.Show(Setup(run, out _));
        page.ShowStep(SetupStep.Controller);
        Headless.Settle();
        var row = Switch(page);
        Assert.False(row.IsOn);
        row.Focus(Avalonia.Input.NavigationMethod.Directional);
        ui.Press(NavAction.Activate);
        Assert.True(row.IsOn);
        Assert.Empty(run.Run);
        Assert.Contains(page.ViewModel.Summary, s => s == (Autostart.Title, "On"));
        Assert.Contains(page.ViewModel.Changes, c => c.StartsWith(Autostart.Title, StringComparison.Ordinal));

        page.ShowStep(SetupStep.TestSwitch);
        page.ShowStep(SetupStep.Controller);
        Headless.Settle();
        Assert.True(Switch(page).IsOn);          // still chosen on coming back to the step
        page.ViewModel.Save(new MemorySettingsStore(), a => a);
        Assert.True(page.ViewModel.Saved);
        Assert.Equal(Command, run.Run["Maru"]);
    });

    [Fact]
    public void Setup_gone_through_without_touching_it_registers_nothing_and_leaves_it_on_where_it_was_on() => Headless.Run(() =>
    {
        var none = new FakeEntries();
        Setup(none, out var store).ViewModel.Save(store, a => a);
        Assert.Empty(none.Run);

        var on = new FakeEntries { Run = { ["Maru"] = Command } };
        var again = Setup(on, out store).ViewModel;
        Assert.True(again.StartWithWindows);
        Assert.DoesNotContain(again.Changes, c => c.StartsWith(Autostart.Title, StringComparison.Ordinal));
        again.Save(store, a => a);
        Assert.Equal(Command, on.Run["Maru"]);
    });

    [Fact]
    public void Setup_says_when_Windows_refused_it_and_Save_can_be_tried_again() => Headless.Run(() =>
    {
        var run = new FakeEntries { Fails = new UnauthorizedAccessException() };
        var vm = Setup(run, out var store).ViewModel;
        vm.SetStartWithWindows(true);
        vm.Save(store, a => a);
        Assert.False(vm.Saved);
        Assert.StartsWith("Settings saved, but", vm.SaveMessage);
        run.Fails = null;
        vm.Save(store, a => a);
        Assert.True(vm.Saved);
        Assert.Equal(Command, run.Run["Maru"]);
    });

    [Fact]
    public void Setup_without_an_installed_Maru_does_not_offer_it() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = (SetupPage)ui.Show(new SetupPage(new SettingsContext { Store = new MemorySettingsStore(), Probe = () => new SimulatedSetupProbe(newPc: true) }));
        page.ShowStep(SetupStep.Controller);
        Headless.Settle();
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<CouchToggleRow>(), r => r.Title == Autostart.Title);
        Assert.DoesNotContain(page.ViewModel.Summary, s => s.Label == Autostart.Title);
    });

    // ---- settings ----

    private static SettingsPage Settings(FakeEntries run) =>
        new(new SettingsContext { Store = new MemorySettingsStore(), Autostart = Over(run) });

    [Fact]
    public void Settings_switches_it_at_once() => Headless.Run(() =>
    {
        var run = new FakeEntries();
        using var ui = new ShellUi();
        var page = (SettingsPage)ui.Show(Settings(run), ShellRoutes.Settings);
        page.ShowGroup(SettingGroup.ControllersAndRemote);
        Headless.Settle();
        var row = Switch(page);
        Assert.False(row.IsOn);
        row.Focus(Avalonia.Input.NavigationMethod.Directional);
        ui.Press(NavAction.Activate);
        Assert.Equal(Command, run.Run["Maru"]);
        ui.Press(NavAction.Activate);
        Assert.Empty(run.Run);

        run.Fails = new UnauthorizedAccessException();
        ui.Press(NavAction.Activate);
        Assert.False(row.IsOn);                  // refused: the switch shows what is so
        Assert.Same(row, ui.Focused);
    });

    [Theory]
    [InlineData("start with windows")]
    [InlineData("restart")]
    public void Find_a_setting_finds_it(string query) => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = (SettingsPage)ui.Show(Settings(new FakeEntries()), ShellRoutes.Settings);
        page.ShowFound(query);
        Headless.Settle();
        Switch(page);
        page.ShowFound("subtitles");
        Headless.Settle();
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<CouchToggleRow>(), r => r.Title == Autostart.Title);
    });

    [Fact]
    public void The_desk_window_has_it_too() => Headless.Run(() =>
    {
        var run = new FakeEntries();
        var view = new DeskSettingsView(new DeskContext { Store = new MemorySettingsStore(), Autostart = Over(run) });
        var window = new Window { Content = view, Width = 1200, Height = 900 };
        window.Show();
        view.Select(nameof(SettingGroup.ControllersAndRemote));
        Headless.Settle();
        var sw = view.GetVisualDescendants().OfType<ToggleSwitch>().Single(t => Equals(t.Tag, Autostart.Title));
        Assert.False(sw.IsChecked);
        sw.IsChecked = true;
        Assert.Equal(Command, run.Run["Maru"]);
        run.Fails = new UnauthorizedAccessException();
        sw.IsChecked = false;
        Headless.Settle();
        Assert.True(sw.IsChecked);               // refused: still on
        window.Close();
    });
}

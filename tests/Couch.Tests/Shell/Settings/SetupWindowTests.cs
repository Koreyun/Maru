using Couch.Core.Settings;
using Couch.Shell.Input;
using Couch.Shell.Pages.Settings;
using Couch.Shell.Pages.Setup;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Shell.Settings;

/// <summary>Maru.exe --setup: leaving setup closes the desk window, and saving writes the mark first.</summary>
public class SetupWindowTests
{
    private static (SettingsContext Ctx, Func<int> Left, Func<int> Pops, Func<int> Marks) Window()
    {
        int left = 0, pops = 0, marks = 0;
        var ctx = new SettingsContext
        {
            Store = new MemorySettingsStore(),
            Pop = () => { pops++; return true; },
            LeaveSetup = () => left++,
            MarkSetupDone = () => { marks++; return "setup: done"; },
            Probe = () => new SimulatedSetupProbe(newPc: true),
        };
        return (ctx, () => left, () => pops, () => marks);
    }

    [Fact]
    public void Back_on_the_first_step_closes_the_setup_window() => Headless.Run(() =>
    {
        var (ctx, left, pops, _) = Window();
        var page = new SetupPage(ctx, new SetupViewModel(new CouchSettings(), ctx.Probe(), _ => ""));
        Assert.True(page.HandleAction(NavAction.Back));
        Assert.Equal(1, left());
        Assert.Equal(0, pops());
    });

    [Fact]
    public void Back_on_a_later_step_goes_one_step_back() => Headless.Run(() =>
    {
        var (ctx, left, _, _) = Window();
        var page = new SetupPage(ctx, new SetupViewModel(new CouchSettings(), ctx.Probe(), _ => ""));
        page.ShowStep(SetupStep.Sound);
        Assert.True(page.HandleAction(NavAction.Back));
        Assert.Equal(SetupStep.Tv, page.ViewModel.Step);
        Assert.Equal(0, left());
    });

    [Fact]
    public void Over_home_back_on_the_first_step_is_left_to_the_frame() => Headless.Run(() =>
    {
        var ctx = new SettingsContext { Store = new MemorySettingsStore(), Probe = () => new SimulatedSetupProbe() };
        var page = new SetupPage(ctx, new SetupViewModel(new CouchSettings(), ctx.Probe(), _ => ""));
        Assert.False(page.HandleAction(NavAction.Back));
    });
}

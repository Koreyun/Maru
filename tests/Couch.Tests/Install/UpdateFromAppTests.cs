using Couch.Core.Install;
using Couch.Shell.Pages.Settings;

namespace Couch.Tests.Install;

/// <summary>
/// Updating from the app (the desk's settings window and the TV's Settings): the flow with a
/// fake update manager (nothing new, available, install, refused during a session), the
/// screen's words for each answer, and the tray coming back exactly as it was started.
/// </summary>
public class UpdateFromAppTests
{
    private const string Root = @"C:\Users\me\AppData\Local\MaruApp";
    private const string Data = @"C:\Users\me\AppData\Local\Maru";
    private static readonly UpdateFeed Folder = UpdateFeed.From(@"C:\Users\me\Desktop\Big Picture V1\artifacts\releases");

    private sealed class FakeManager : IUpdater
    {
        public bool IsInstalled => true;
        public string CurrentVersion => "0.1.0";
        public string InstallRoot => Root;
        public string? PendingVersion { get; private set; }
        public string? Offers { get; init; }
        public int Downloads, Applies;
        public string[]? RestartArgs = ["unset"];
        public string? Check() => Offers;
        public void Download(Action<int> progress) { Downloads++; PendingVersion = Offers; }
        public void ApplyAfterExit(string[]? restartArgs) { Applies++; RestartArgs = restartArgs; }
    }

    private static UpdateReport Run(FakeManager m, UpdateStep step, RunningAgent? agent, bool stateSaysCouch = false,
        ReopenAfterUpdate reopen = ReopenAfterUpdate.SettingsWindow) =>
        new UpdateFlow(m, Folder, () => stateSaysCouch, Data, Serilog.Core.Logger.None).Run(step, () => agent, reopen);

    private static readonly RunningAgent LiveTray = new(false, ["tray", "--live"]);

    [Fact]
    public async Task Nothing_new_says_up_to_date_and_offers_no_install()
    {
        var m = new FakeManager();
        var model = new UpdatesModel(step => Task.FromResult(Run(m, step, LiveTray)), "0.1.0");
        Assert.Equal(UpdatesModel.NotCheckedText, model.Headline);
        Assert.Equal("Version 0.1.0", model.CurrentLine);
        await model.Check();
        Assert.Equal("Maru is up to date", model.Headline);
        Assert.Equal("", model.Message); // the headline already says it
        Assert.False(model.CanApply);
        Assert.Equal(0, m.Downloads + m.Applies);
    }

    [Fact]
    public async Task Available_says_both_versions_then_installs_and_restarts()
    {
        var m = new FakeManager { Offers = "0.1.1" };
        var model = new UpdatesModel(step => Task.FromResult(Run(m, step, LiveTray)), "0.1.0");
        await model.Check();
        Assert.Equal("Update available: 0.1.0 → 0.1.1", model.Headline);
        // Said once: no "Version 0.1.0" line over it and no "Maru 0.1.1 is available." under it.
        Assert.Equal("", model.CurrentLine);
        Assert.Equal("", model.Message);
        Assert.True(model.CanApply);
        Assert.Equal(0, m.Downloads + m.Applies);

        await model.Apply();
        Assert.Equal((1, 1), (m.Downloads, m.Applies));
        Assert.True(model.Closing);
        // The settings window and the live tray both come back on the new version.
        Assert.Equal(["relaunch", "--settings-window", "--", "tray", "--live"], m.RestartArgs!);
    }

    [Fact]
    public async Task Install_is_refused_while_the_agent_says_a_session_is_on()
    {
        var m = new FakeManager { Offers = "0.1.1" };
        var model = new UpdatesModel(step => Task.FromResult(Run(m, step, new RunningAgent(true, ["tray", "--live"]))), "0.1.0");
        await model.Check();
        await model.Apply();
        Assert.Equal(0, m.Applies);
        Assert.False(model.Closing);
        Assert.Equal(UpdateRules.SessionWaitText, model.Headline);
        Assert.Equal(UpdateState.WaitingForDesk, model.Last!.State);
    }

    [Fact]
    public void Install_is_refused_when_only_the_state_file_says_a_session_is_on()
    {
        var m = new FakeManager { Offers = "0.1.1" };
        var r = Run(m, UpdateStep.Apply, LiveTray, stateSaysCouch: true);
        Assert.Equal(UpdateState.WaitingForDesk, r.State);
        Assert.Equal(0, m.Applies);
    }

    [Fact]
    public void The_agent_is_asked_only_when_installing()
    {
        int asked = 0;
        var m = new FakeManager { Offers = "0.1.1" };
        var flow = new UpdateFlow(m, Folder, () => false, Data, Serilog.Core.Logger.None);
        flow.Run(UpdateStep.Check, () => { asked++; return LiveTray; });
        Assert.Equal(0, asked);
        flow.Run(UpdateStep.Apply, () => { asked++; return LiveTray; });
        Assert.Equal(1, asked);
    }

    // ---- the tray comes back as it was started ----

    [Theory]
    [InlineData(new[] { "tray", "--live" }, new[] { "relaunch", "--", "tray", "--live" })]
    [InlineData(new[] { "tray" }, new[] { "relaunch", "--", "tray" })] // a dry-run tray stays a dry run
    [InlineData(new[] { "tray", "--live", "--address", "192.168.1.50" }, new[] { "relaunch", "--", "tray", "--live", "--address", "192.168.1.50" })]
    public void The_trays_arguments_are_kept(string[] started, string[] restart) =>
        Assert.Equal(restart, UpdateRules.RestartArgs(new RunningAgent(false, started))!);

    [Fact]
    public void The_windows_say_which_they_are_in_the_words_the_agent_reads()
    {
        Assert.Equal(ReopenAfterUpdate.Shell, UpdateRules.ParseReopen(AgentUpdates.FromShell));
        Assert.Equal(ReopenAfterUpdate.SettingsWindow, UpdateRules.ParseReopen(AgentUpdates.FromSettingsWindow));
    }

    [Fact]
    public void Only_a_tray_is_started_again()
    {
        // A watch or couch run belongs to a terminal; nothing is started for it (and no window asked).
        Assert.Null(UpdateRules.RestartArgs(new RunningAgent(false, ["watch", "--live"])));
        Assert.Null(UpdateRules.RestartArgs(null));
        // ...but the window the update came from still comes back.
        Assert.Equal(["relaunch", "--shell"], UpdateRules.RestartArgs(new RunningAgent(false, ["watch"]), ReopenAfterUpdate.Shell)!);
    }

    [Fact]
    public void An_agent_that_did_not_say_is_the_usual_live_tray()
    {
        Assert.Equal(LaunchRules.TrayArguments, UpdateRules.TrayArgs(new RunningAgent(false, null)));
        Assert.Equal(["relaunch", "--", "tray", "--live"], UpdateRules.RestartArgs(new RunningAgent(false, null))!);
    }

    [Theory]
    [InlineData(ReopenAfterUpdate.None)]
    [InlineData(ReopenAfterUpdate.Shell)]
    [InlineData(ReopenAfterUpdate.SettingsWindow)]
    public void Relaunch_reads_back_what_restart_wrote(ReopenAfterUpdate reopen)
    {
        var args = UpdateRules.RestartArgs(LiveTray, reopen)!;
        var plan = UpdateRules.ParseRelaunch(args)!;
        Assert.Equal(["tray", "--live"], plan.TrayArgs);
        Assert.Equal(reopen, plan.Reopen);
    }

    [Fact]
    public void Relaunch_without_a_tray_only_opens_the_window()
    {
        var plan = UpdateRules.ParseRelaunch(["relaunch", "--settings-window"])!;
        Assert.Null(plan.TrayArgs);
        Assert.Equal(ReopenAfterUpdate.SettingsWindow, plan.Reopen);
        Assert.Null(UpdateRules.ParseRelaunch(["tray", "--live"]));
        Assert.Null(UpdateRules.ParseRelaunch([]));
    }

    [Theory]
    [InlineData("shell", ReopenAfterUpdate.Shell)]
    [InlineData("settings-window", ReopenAfterUpdate.SettingsWindow)]
    [InlineData("settings", ReopenAfterUpdate.SettingsWindow)]
    [InlineData("", ReopenAfterUpdate.None)]
    [InlineData("nonsense", ReopenAfterUpdate.None)]
    public void Reopen_words(string word, ReopenAfterUpdate expected) => Assert.Equal(expected, UpdateRules.ParseReopen(word));
}

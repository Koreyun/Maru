using Couch.Core.Install;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

public class FrontendChoiceTests : SessionTestBase
{
    [Fact]
    public void The_couch_shell_is_the_default_frontend()
    {
        Assert.Equal("couch", TestPc.Settings.Frontend);
        var choices = SettingsCatalog.Get(nameof(CouchSettings.Frontend)).Choices.Select(c => c.Value);
        Assert.Equal(["couch", "none"], choices); // no other library apps (2026-12-14)
    }

    [Fact]
    public void The_shell_is_used_when_it_is_found()
    {
        var s = TestPc.Settings;
        var r = FrontendChoice.Resolve(s, @"C:\MaruApp\current\Maru.exe");
        Assert.False(r.FellBack);
        Assert.Same(s, r.Settings);
        Assert.Equal(@"frontend: couch, the Maru shell at C:\MaruApp\current\Maru.exe", r.Line);
    }

    [Fact]
    public void Without_the_shell_no_frontend_opens()
    {
        var s = TestPc.Settings;
        var r = FrontendChoice.Resolve(s, null);
        Assert.True(r.FellBack);
        Assert.Equal("none", r.Settings.Frontend);
        Assert.Equal("couch", s.Frontend); // the user's settings are not changed, only this run's copy
        Assert.Contains("the Maru shell was not found (Maru.exe next to maru-agent.exe); no frontend opens this run", r.Line);

        var configured = FrontendChoice.Resolve(TestPc.After(new CouchSettings { ShellExe = @"D:\Missing\Maru.exe" }), null);
        Assert.Contains(@"(D:\Missing\Maru.exe)", configured.Line);
    }

    [Fact]
    public void None_is_left_as_chosen()
    {
        var r = FrontendChoice.Resolve(TestPc.After(new CouchSettings { Frontend = "none" }), null);
        Assert.False(r.FellBack);
        Assert.Equal("none", r.Settings.Frontend);
    }

    // ---- the hand-off: couch mode tells an open shell to come forward ----

    [Fact]
    public void Entering_couch_mode_raises_started_once_after_the_frontend_and_before_the_cover_lifts()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Started += () => W.Note("hw: shell asked to come forward");

        Assert.True(session.Enter());

        var hw = W.Hardware();
        int started = hw.IndexOf("shell asked to come forward");
        Assert.Equal(1, hw.Count(l => l == "shell asked to come forward"));
        Assert.True(hw.IndexOf("curtain show STARTING") < started);
        Assert.True(hw.IndexOf("frontend start") < started);
        Assert.True(started < hw.IndexOf("curtain hide")); // still covered when the shell comes forward
    }

    [Fact]
    public void An_already_open_shell_is_brought_forward_too()
    {
        // The tray's Open Couch left the shell running at the desk; couch mode reuses it.
        W.Frontend.Open = true;
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        int raised = 0;
        session.Started += () => raised++;
        session.Enter();
        Assert.Equal(1, raised);
        Assert.Equal(0, W.Frontend.Starts);
    }

    [Fact]
    public void A_second_enter_during_couch_mode_never_pulls_the_shell_over_a_game()
    {
        var session = W.Session();
        session.Enter();
        int raised = 0;
        session.Started += () => raised++;
        Assert.False(session.Enter());
        Assert.Equal(0, raised);
    }

    [Fact]
    public void The_controller_watcher_entering_brings_the_shell_forward()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        int raised = 0;
        session.Started += () => raised++;
        var watcher = Watcher(session);
        W.Controller.Mask = 1;
        W.Controller.Hid = true;
        watcher.Step();
        Assert.True(State.Couch);
        Assert.Equal(1, raised);
    }

    // ---- the Start menu shortcut ----

    [Fact]
    public void Started_bare_an_installed_copy_starts_the_tray_and_a_build_prints_help()
    {
        Assert.Equal(NoCommandAction.Tray, LaunchRules.NoCommand(installed: true));
        Assert.Equal(NoCommandAction.Help, LaunchRules.NoCommand(installed: false));
        Assert.Equal(["tray", "--live"], LaunchRules.TrayArguments); // the same as start with Windows
    }

    [Fact]
    public void The_tray_tooltip_says_where_things_stand()
    {
        Assert.Equal("Maru: at the desk\nWin+Alt+C switches", TrayText.Tooltip(false, true, "Win+Alt+C"));
        Assert.Equal("Maru: on the TV (dry run)", TrayText.Tooltip(true, false, ""));
        Assert.True(TrayText.Tooltip(true, false, new string('x', 300)).Length <= TrayText.MaxTooltip);
    }
}

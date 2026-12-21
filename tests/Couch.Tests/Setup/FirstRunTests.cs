using Couch.Core.IO;
using Couch.Core.Setup;
using Couch.Tests.Fakes;

namespace Couch.Tests.Setup;

public class FirstRunTests
{
    private static readonly AppPaths Paths = new(@"C:\Users\test\AppData\Local"); // never the real data folder
    private static readonly DateTime Now = new(2026, 11, 16, 21, 0, 0, DateTimeKind.Utc);

    /// <summary>What Windows has seen on the owner's PC: the TV as a ghost entry, and both desk screens.</summary>
    private static readonly string[] OwnersScreens = ["HEC002F", "GSM5CE9", "AOC2590"];

    /// <summary>Somebody else's PC: a Samsung TV and a Dell monitor.</summary>
    private static readonly string[] OtherScreens = ["SAM7066", "DEL41A9"];

    private static FirstRun For(FakeFileSystem files, string[]? screens = null) =>
        new(files, Paths, screens is null ? null : () => screens);

    [Fact]
    public void A_new_install_needs_setup()
    {
        var files = new FakeFileSystem();
        Assert.True(For(files, OtherScreens).IsNeeded());
        var (check, line) = For(files, OtherScreens).Settle("1.0.0", Now);
        Assert.True(check.IsNeeded);
        Assert.Contains("not done yet", line);
        Assert.Empty(files.Writes); // nothing written while setup is still to do
    }

    [Fact]
    public void Saving_in_the_desk_settings_window_does_not_count_as_setup()
    {
        // The old rule: any settings.json meant "set up". The desk window writes one for a theme change.
        var files = new FakeFileSystem();
        files.Files[Paths.SettingsFile] = """{ "Theme": "midnight" }""";
        Assert.True(For(files, OtherScreens).IsNeeded());
    }

    [Fact]
    public void Settings_with_screens_this_pc_has_never_seen_still_need_setup()
    {
        // The defaults are the owner's screens: on another PC they match nothing.
        var files = new FakeFileSystem();
        files.Files[Paths.SettingsFile] = """{ "MediaFolders": [ "D:\\movies" ] }""";
        Assert.True(For(files, OtherScreens).IsNeeded());
        Assert.True(For(files).IsNeeded()); // no list of screens: the screen rule cannot pass
    }


    [Fact]
    public void Only_the_tv_matching_is_not_enough()
    {
        var files = new FakeFileSystem();
        files.Files[Paths.SettingsFile] = "{}";
        Assert.True(For(files, ["HEC002F", "DEL41A9"]).IsNeeded());
    }

    [Fact]
    public void An_earlier_couch_session_counts_as_set_up()
    {
        var files = new FakeFileSystem();
        files.Files[Path.Combine(Paths.DataDirectory, "state.json")] = """{ "Couch": false, "CouchSinceTicks": 639303946384788605 }""";
        var check = For(files).Check();
        Assert.True(check.Done);
        Assert.Contains("couch session", check.Evidence);
    }

    [Fact]
    public void A_state_file_without_a_session_does_not_count()
    {
        var files = new FakeFileSystem();
        files.Files[Path.Combine(Paths.DataDirectory, "state.json")] = """{ "Couch": false, "CouchSinceTicks": 0, "LastRunTicks": 5 }""";
        Assert.True(For(files).IsNeeded());
        files.Files[Path.Combine(Paths.DataDirectory, "state.json")] = "not json";
        Assert.True(For(files).IsNeeded());
    }

    [Fact]
    public void A_dry_run_session_does_not_count()
    {
        var files = new FakeFileSystem();
        files.Files[Path.Combine(Paths.DataDirectory, "dry-run", "state.json")] = """{ "Couch": true, "CouchSinceTicks": 5 }""";
        Assert.True(For(files).IsNeeded());
    }

    [Fact]
    public void An_old_scripts_settings_file_alone_does_not_count_as_set_up()
    {
        var files = new FakeFileSystem();
        files.Files[@"C:\Users\test\AppData\Local\CouchMode\settings.ps1"] = "$TvHdmiPort = 3";
        Assert.True(For(files).IsNeeded());
    }


    [Fact]
    public void Finishing_setup_writes_the_mark_with_the_date_and_version()
    {
        var files = new FakeFileSystem();
        var run = For(files, OtherScreens);
        Assert.True(run.IsNeeded());
        run.MarkDone("1.0.0-rc.1", Now);
        var check = run.Check();
        Assert.True(check.Done);
        Assert.Equal(FirstRun.BySetup, check.Mark!.How);
        Assert.Equal("1.0.0-rc.1", check.Mark.Version);
        Assert.Contains("\"Completed\": \"2026-11-16T21:00:00Z\"", files.Files[run.MarkFile]);
        Assert.Contains("setup: done (setup on 2026-11-16 by version 1.0.0-rc.1", run.Settle("1.0.0", Now).Line);
    }

    [Fact]
    public void A_damaged_mark_still_counts_as_done()
    {
        var files = new FakeFileSystem();
        files.Files[Path.Combine(Paths.DataDirectory, FirstRun.FileName)] = "{ oops";
        Assert.True(For(files).Check().Done);
    }

    [Fact]
    public void A_mark_that_cannot_be_written_is_logged_and_still_lets_this_run_in()
    {
        var files = new FakeFileSystem { FailWrites = true };
        files.Files[Path.Combine(Paths.DataDirectory, "state.json")] = """{ "Couch": true, "CouchSinceTicks": 5 }""";
        var (check, line) = For(files).Settle("1.0.0", Now);
        Assert.True(check.Done);
        Assert.Contains("could not write", line);
    }

    [Fact]
    public void The_gate_says_no_and_logs_until_setup_writes_the_mark()
    {
        var files = new FakeFileSystem();
        var run = For(files, OtherScreens);
        var gate = new SetupGate(run, run.Check());
        var log = new List<string>();
        Assert.False(gate.Allows("hotkey: switch", ListSink.Logger(log)));
        Assert.Contains(log, l => l.StartsWith("hotkey: switch: not set up yet", StringComparison.Ordinal));
        run.MarkDone("1.0.0", Now); // the shell's setup saved
        Assert.True(gate.IsSetUp);
        Assert.True(gate.Allows("hotkey: switch", ListSink.Logger(log)));
        Assert.True(SetupGate.Open.IsSetUp);
    }
}

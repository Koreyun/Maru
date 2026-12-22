using Couch.Core.Install;
using Serilog;

namespace Couch.Tests.Install;

public class UpdateFlowTests
{
    private const string Root = @"C:\Users\me\AppData\Local\MaruApp";
    private const string Data = @"C:\Users\me\AppData\Local\Maru";
    private static readonly UpdateFeed Folder = UpdateFeed.From(@"C:\feed");

    /// <summary>Velopack as the flow sees it; records what was asked.</summary>
    private sealed class FakeUpdater : IUpdater
    {
        public bool IsInstalled { get; set; } = true;
        public bool ApplyThrows { get; set; }
        public string CurrentVersion { get; set; } = "0.1.0";
        public string InstallRoot { get; set; } = Root;
        public string? PendingVersion { get; set; }
        public string? Feed { get; set; }
        public bool CheckThrows { get; set; }
        public int Checks, Downloads, Applies;
        public string[]? RestartArgs = ["unset"];
        public long? DownloadBytes { get; set; }
        public long? FreeBytes { get; set; }

        public string? Check()
        {
            Checks++;
            if (CheckThrows) throw new HttpRequestException("no network");
            return Feed;
        }

        public void Download(Action<int> progress)
        {
            Downloads++;
            progress(0);
            progress(100);
            PendingVersion = Feed;
        }

        public void ApplyAfterExit(string[]? restartArgs)
        {
            Applies++;
            if (ApplyThrows) throw new InvalidOperationException("Update.exe is not there");
            RestartArgs = restartArgs;
        }
    }

    private static UpdateReport Run(FakeUpdater u, UpdateStep step, bool couch = false, bool tray = false, UpdateFeed? feed = null, string data = Data,
        RunningAgent? agent = null, ReopenAfterUpdate reopen = ReopenAfterUpdate.None) =>
        new UpdateFlow(u, feed ?? Folder, () => couch, data, Serilog.Core.Logger.None)
            .Run(step, () => agent ?? (tray ? new RunningAgent(false, null) : null), reopen);

    [Fact]
    public void The_tray_comes_back_when_it_quit_for_an_updater_that_did_not_start()
    {
        IReadOnlyList<string>? started = null;
        UpdateReport Apply(FakeUpdater u) => new UpdateFlow(u, Folder, () => false, Data, Serilog.Core.Logger.None, stopTray: () => "quit", startTray: a => started = a)
            .Run(UpdateStep.Apply, () => new RunningAgent(false, ["tray", "--live"]));

        Assert.Equal(UpdateState.Applying, Apply(new FakeUpdater { Feed = "0.2.0" }).State);
        Assert.Null(started); // Velopack starts it on the new version

        Assert.Equal(UpdateState.Failed, Apply(new FakeUpdater { Feed = "0.2.0", ApplyThrows = true }).State);
        Assert.Equal(["tray", "--live"], started);
    }

    private const long Mb = 1024 * 1024;

    [Fact]
    public void A_drive_without_room_for_the_update_is_said_before_any_download()
    {
        var u = new FakeUpdater { Feed = "0.2.0", DownloadBytes = 300 * Mb, FreeBytes = 250 * Mb };
        var r = Run(u, UpdateStep.Download);
        Assert.Equal(UpdateState.Failed, r.State);
        Assert.Equal(0, u.Downloads);
        Assert.Equal("The update needs about 1.1 GB free on C:, and 0.2 GB is free. Free some space there and try again.", r.Message);
        Assert.Equal("0.2.0", r.Available);
    }

    [Fact]
    public void With_room_or_when_the_sizes_are_not_known_it_downloads_as_before()
    {
        var roomy = new FakeUpdater { Feed = "0.2.0", DownloadBytes = 300 * Mb, FreeBytes = 20_000 * Mb };
        Assert.Equal(UpdateState.Downloaded, Run(roomy, UpdateStep.Download).State);
        Assert.Equal(1, roomy.Downloads);

        var unknown = new FakeUpdater { Feed = "0.2.0" }; // a feed or drive that does not say
        Assert.Equal(UpdateState.Downloaded, Run(unknown, UpdateStep.Download).State);
        Assert.Equal(1, unknown.Downloads);

        var already = new FakeUpdater { Feed = "0.2.0", PendingVersion = "0.2.0", DownloadBytes = 300 * Mb, FreeBytes = 1 * Mb };
        Assert.Equal(UpdateState.Downloaded, Run(already, UpdateStep.Download).State); // downloaded before: no room needed
    }

    [Theory]
    [InlineData(300, 1100, true)]   // exactly the package three times over and the margin
    [InlineData(300, 1099, false)]
    [InlineData(0, 1, true)]        // a size of nothing: not known
    public void The_room_is_the_package_three_times_over_and_a_margin(long packageMb, long freeMb, bool enough)
    {
        Assert.Equal(enough, UpdateRules.Room(packageMb * Mb, freeMb * Mb, Root).Allowed);
        Assert.True(UpdateRules.Room(null, 1, Root).Allowed);
        Assert.True(UpdateRules.Room(300 * Mb, null, Root).Allowed);
    }

    [Fact]
    public void Off_feed_never_asks_velopack_anything()
    {
        var u = new FakeUpdater { Feed = "0.1.1" };
        var r = Run(u, UpdateStep.Apply, feed: UpdateFeed.From(""));
        Assert.Equal(UpdateState.Off, r.State);
        Assert.Equal(0, u.Checks + u.Downloads + u.Applies);
    }

    [Fact]
    public void A_build_folder_copy_is_never_updated()
    {
        var u = new FakeUpdater { IsInstalled = false, Feed = "0.1.1" };
        var r = Run(u, UpdateStep.Apply);
        Assert.Equal(UpdateState.NotInstalled, r.State);
        Assert.Equal(UpdateRules.NotInstalledText, r.Message);
        Assert.Equal(0, u.Checks + u.Downloads + u.Applies);
    }

    [Fact]
    public void Check_reports_and_downloads_nothing()
    {
        var u = new FakeUpdater { Feed = "0.1.1" };
        var r = Run(u, UpdateStep.Check);
        Assert.Equal(UpdateState.Available, r.State);
        Assert.Equal(("0.1.0", "0.1.1"), (r.Current, r.Available));
        Assert.True(r.CanApply);
        Assert.Equal(0, u.Downloads + u.Applies);
    }

    [Fact]
    public void Up_to_date_does_nothing_more()
    {
        var u = new FakeUpdater();
        var r = Run(u, UpdateStep.Apply);
        Assert.Equal(UpdateState.UpToDate, r.State);
        Assert.False(r.CanApply);
        Assert.Equal(0, u.Downloads + u.Applies);
    }

    [Fact]
    public void Download_fetches_but_does_not_apply()
    {
        var u = new FakeUpdater { Feed = "0.1.1" };
        var r = Run(u, UpdateStep.Download);
        Assert.Equal(UpdateState.Downloaded, r.State);
        Assert.Equal((1, 0), (u.Downloads, u.Applies));
    }

    [Fact]
    public void Apply_at_the_desk_downloads_then_applies()
    {
        var u = new FakeUpdater { Feed = "0.1.1" };
        var r = Run(u, UpdateStep.Apply);
        Assert.Equal(UpdateState.Applying, r.State);
        Assert.Equal((1, 1), (u.Downloads, u.Applies));
        Assert.Null(u.RestartArgs); // no tray was running: nothing to start again
    }

    [Fact]
    public void Apply_restarts_the_tray_when_it_was_running()
    {
        var u = new FakeUpdater { Feed = "0.1.1" };
        Run(u, UpdateStep.Apply, tray: true);
        // An agent that did not say how it was started: the tray as start with Windows starts it.
        Assert.Equal(["relaunch", "--", "tray", "--live"], u.RestartArgs!);
    }

    [Fact]
    public void Apply_asks_the_tray_to_quit_before_the_updater_starts_and_restarts_it_as_it_was()
    {
        // 2026-11-17: Velopack killed the tray itself; quitting first lets it put its icon away and
        // close cleanly, and the updater (which cannot wait for this process) finds nothing to stop.
        var u = new FakeUpdater { Feed = "0.1.1" };
        var order = new List<string>();
        var flow = new UpdateFlow(u, Folder, () => false, Data, Serilog.Core.Logger.None,
            stopTray: () => { order.Add($"stop tray (applies {u.Applies})"); return "the tray quit in 0.4 s"; });
        var r = flow.Run(UpdateStep.Apply, () => new RunningAgent(false, ["tray", "--live"]));
        Assert.Equal(UpdateState.Applying, r.State);
        Assert.Equal(["stop tray (applies 0)"], order);
        Assert.Equal(1, u.Applies);
        Assert.Equal(["relaunch", "--", "tray", "--live"], u.RestartArgs!);
    }

    [Fact]
    public void Apply_with_no_agent_running_stops_nothing_and_a_refused_apply_never_stops_the_tray()
    {
        var u = new FakeUpdater { Feed = "0.1.1" };
        int stops = 0;
        new UpdateFlow(u, Folder, () => false, Data, Serilog.Core.Logger.None, stopTray: () => { stops++; return ""; })
            .Run(UpdateStep.Apply, () => null);
        Assert.Equal(0, stops);
        new UpdateFlow(u, Folder, () => true, Data, Serilog.Core.Logger.None, stopTray: () => { stops++; return ""; })
            .Run(UpdateStep.Apply, () => new RunningAgent(true, ["tray", "--live"]));
        Assert.Equal(0, stops);
    }

    [Fact]
    public void Apply_never_happens_during_a_couch_session()
    {
        var u = new FakeUpdater { Feed = "0.1.1" };
        var r = Run(u, UpdateStep.Apply, couch: true);
        Assert.Equal(UpdateState.WaitingForDesk, r.State);
        Assert.Equal(UpdateRules.SessionWaitText, r.Message);
        Assert.Equal(0, u.Applies);
        Assert.Equal(1, u.Downloads); // fetched, so it is ready at the desk
    }

    [Fact]
    public void An_earlier_download_is_applied_without_downloading_again()
    {
        var u = new FakeUpdater { Feed = "0.1.1", PendingVersion = "0.1.1" };
        Assert.Equal(UpdateState.Downloaded, Run(u, UpdateStep.Check).State);
        var r = Run(u, UpdateStep.Apply);
        Assert.Equal(UpdateState.Applying, r.State);
        Assert.Equal((0, 1), (u.Downloads, u.Applies));
    }

    [Fact]
    public void A_waiting_download_is_still_applied_when_the_feed_is_quiet()
    {
        var u = new FakeUpdater { Feed = null, PendingVersion = "0.1.1" };
        var r = Run(u, UpdateStep.Apply);
        Assert.Equal(UpdateState.Applying, r.State);
        Assert.Equal("0.1.1", r.Available);
    }

    [Fact]
    public void An_install_folder_overlapping_the_data_folder_is_refused()
    {
        var u = new FakeUpdater { Feed = "0.1.1", InstallRoot = Data };
        var r = Run(u, UpdateStep.Apply);
        Assert.Equal(UpdateState.Failed, r.State);
        Assert.Contains("overlap", r.Message);
        Assert.Equal(0, u.Downloads + u.Applies);
    }

    [Fact]
    public void A_feed_error_is_a_failed_report_not_a_crash()
    {
        var u = new FakeUpdater { CheckThrows = true };
        var r = Run(u, UpdateStep.Check);
        Assert.Equal(UpdateState.Failed, r.State);
        Assert.StartsWith("The update did not work.", r.Message);
        Assert.DoesNotContain("no network", r.Message); // the raw text is for the log
    }

    [Fact]
    public void A_downloaded_update_is_installed_without_the_internet()
    {
        var u = new FakeUpdater { CheckThrows = true, PendingVersion = "0.2.0" };
        var r = Run(u, UpdateStep.Apply);
        Assert.Equal(UpdateState.Applying, r.State);
        Assert.Equal("0.2.0", r.Available);
        Assert.Equal((0, 1), (u.Downloads, u.Applies));
        // Asking says so too, or "Install and restart" could not be reached on any screen.
        var asked = Run(u, UpdateStep.Check);
        Assert.Equal((UpdateState.Downloaded, "0.2.0", true), (asked.State, asked.Available, asked.CanApply));
        Assert.Contains("could not be reached", asked.Message);
        Assert.Equal(UpdateState.Downloaded, Run(u, UpdateStep.Download).State);
        // With nothing downloaded it still says that it could not.
        Assert.Equal(UpdateState.Failed, Run(new FakeUpdater { CheckThrows = true }, UpdateStep.Check).State);
    }

    [Theory]
    [InlineData(@"C:\a\MaruApp", @"C:\a\Maru", false)]
    [InlineData(@"C:\a\Maru", @"C:\a\MaruApp", false)]
    [InlineData(@"C:\a\Couch", @"C:\a\Couch\", true)]
    [InlineData(@"C:\a\Couch\app", @"c:/a/couch", true)]
    [InlineData(@"C:\a\Couch", @"C:\a\Couch\data", true)]
    [InlineData("", @"C:\a\Couch", false)]
    public void Overlaps_is_whole_folders_only(string a, string b, bool expected) =>
        Assert.Equal(expected, UpdateRules.Overlaps(a, b));

    [Fact]
    public void Decide_checks_need_no_install_folder_but_apply_needs_a_safe_one()
    {
        var facts = new UpdateFacts(Folder, true, false, "0.1.1", false, Root, Data);
        Assert.True(UpdateRules.Decide(UpdateStep.Check, facts with { InstallRoot = Data }).Allowed);
        Assert.False(UpdateRules.Decide(UpdateStep.Apply, facts with { InstallRoot = Data }).Allowed);
        Assert.True(UpdateRules.Decide(UpdateStep.Apply, facts).Allowed);
        Assert.False(UpdateRules.Decide(UpdateStep.Apply, facts with { InCouchSession = true }).Allowed);
        Assert.False(UpdateRules.Decide(UpdateStep.Apply, facts with { Available = null }).Allowed);
        Assert.True(UpdateRules.Decide(UpdateStep.Apply, facts with { Available = null, Downloaded = true }).Allowed);
        Assert.False(UpdateRules.Decide(UpdateStep.Download, facts with { Downloaded = true }).Allowed);
        Assert.False(UpdateRules.Decide(UpdateStep.Check, facts with { Feed = UpdateFeed.From("http://x") }).Allowed);
    }

    [Fact]
    public void Report_round_trips_through_one_json_line()
    {
        var r = new UpdateReport(UpdateState.WaitingForDesk, "0.1.0", "0.1.1", "waits");
        string output = "some log text\r\n" + r.ToJson() + "\r\n";
        Assert.Equal(r, UpdateReport.Parse(output));
        Assert.Contains("\"state\":\"waitingForDesk\"", r.ToJson());
        Assert.Equal("Installed 0.1.0 · Available 0.1.1", r.VersionLine);
    }

    [Theory]
    [InlineData("")]
    [InlineData("usage: maru-agent ...")]
    [InlineData("{ not json")]
    public void Unreadable_agent_output_is_a_failed_report(string output) =>
        Assert.Equal(UpdateState.Failed, UpdateReport.Parse(output).State);

    [Theory]
    [InlineData("1.0.5-beta.1", false, false)]
    [InlineData("1.0.5-beta.1", true, true)]
    [InlineData("1.0.5", false, true)]
    [InlineData("1.0.5", true, true)]
    [InlineData("1.0.5+build-7", false, true)] // a dash in the build's own label is not a test version
    public void Test_versions_are_offered_only_to_those_who_asked(string version, bool testVersions, bool offered) =>
        Assert.Equal(offered, UpdateRules.Offers(version, testVersions));
}

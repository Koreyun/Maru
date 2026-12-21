using Couch.Core.Saves;
using Couch.Tests.Fakes;

namespace Couch.Tests.Saves;

/// <summary>
/// Item 30: save backups through Ludusavi's documented command line, with fixture answers shaped
/// as its --api schema (docs/schema/general-output.yaml). Ludusavi itself never runs in a test.
/// </summary>
public class LudusaviTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Ludusavi", name));

    /// <summary>Ludusavi stood in for: answers by command, and every call written down.</summary>
    private sealed class FakeLudusavi : ILudusaviRunner
    {
        public List<string> Calls { get; } = [];
        public Dictionary<string, LudusaviRun> Answers { get; } = [];

        public Task<LudusaviRun> RunAsync(string exe, IReadOnlyList<string> arguments, CancellationToken cancel)
        {
            Calls.Add(string.Join(' ', arguments));
            return Task.FromResult(Answers.TryGetValue(arguments[0], out var a) ? a : new LudusaviRun(1, "", "no matches"));
        }
    }

    private readonly FakeLudusavi _cli = new();
    private bool _gameRunning;
    private string? _exe = @"C:\Tools\ludusavi.exe";

    private SaveBackups Saves(FakeWorld? w = null) => new(_cli, () => _exe, () => _gameRunning, (w ?? new FakeWorld()).Log);

    // ---- the arguments ----

    [Fact]
    public void The_arguments_are_the_documented_ones_and_a_name_stays_one_argument()
    {
        Assert.Equal(["backup", "--force", "--api", "Baldur's Gate 3"], LudusaviCli.Backup("Baldur's Gate 3"));
        Assert.Equal(["restore", "--force", "--api", "Hollow Knight"], LudusaviCli.Restore("Hollow Knight"));
        Assert.Equal(["restore", "--force", "--api", "--backup", "backup-20261110T201500Z", "Hollow Knight"], LudusaviCli.Restore("Hollow Knight", "backup-20261110T201500Z"));
        Assert.Equal(["backups", "--api", "Hollow Knight"], LudusaviCli.Backups("Hollow Knight"));
        Assert.Equal(["find", "--api", "--steam-id", "367520"], LudusaviCli.FindBySteamId("367520"));
        Assert.Equal(["find", "--api", "--normalized", "hollow knight"], LudusaviCli.FindByName("hollow knight"));
    }

    // ---- reading the answers ----

    [Fact]
    public void A_backup_answer_counts_the_files_copied_and_the_bytes()
    {
        var (ok, files, bytes, problem) = LudusaviCli.Operation(Fixture("backup.json"), "Hollow Knight");
        Assert.True(ok);
        Assert.Equal(2, files); // the ignored file is not counted
        Assert.Equal(1258291, bytes);
        Assert.Equal("", problem);
        Assert.Equal("1.2 MB", LudusaviCli.Size(bytes));
    }

    [Fact]
    public void Failures_unknown_games_and_empty_or_broken_answers_are_failures()
    {
        Assert.Equal((false, 0, 0L, "some files could not be copied"), LudusaviCli.Operation(Fixture("backup-failed.json"), "Hollow Knight"));
        Assert.Equal("Ludusavi does not know Not A Real Game", LudusaviCli.Operation(Fixture("unknown.json"), "x").Problem);
        Assert.False(LudusaviCli.Operation("", "x").Ok);
        Assert.False(LudusaviCli.Operation("error: the argument '--api' cannot be used", "x").Ok);
    }

    [Fact]
    public void The_backups_list_is_newest_first_and_skips_entries_it_cannot_read()
    {
        var list = LudusaviCli.BackupList(Fixture("backups.json"), "Hollow Knight");
        Assert.Equal(["backup-20261116T221030Z-diff", "backup-20261110T201500Z"], list.Select(b => b.Id));
        Assert.Equal(new DateTime(2026, 11, 16, 22, 10, 30, DateTimeKind.Utc), list[0].WhenUtc);
        Assert.Equal(DateTimeKind.Utc, list[0].WhenUtc.Kind);
        Assert.Equal("Before the last boss", list[0].Comment);
        Assert.True(list[0].Locked);
        Assert.Empty(LudusaviCli.BackupList("", "x"));
    }

    // ---- finding it ----

    [Fact]
    public void Ludusavi_is_looked_for_in_the_setting_then_PATH_then_the_package_managers_places()
    {
        var c = LudusaviFinder.Candidates(@"""D:\Apps\ludusavi.exe"" ", @"C:\Windows;C:\Tools\", @"C:\Users\n\AppData\Local", @"C:\Users\n", @"C:\Program Files");
        Assert.Equal(
        [
            @"D:\Apps\ludusavi.exe", @"C:\Windows\ludusavi.exe", @"C:\Tools\ludusavi.exe",
            @"C:\Users\n\AppData\Local\Microsoft\WinGet\Links\ludusavi.exe", @"C:\Users\n\scoop\shims\ludusavi.exe",
            @"C:\Users\n\.cargo\bin\ludusavi.exe", @"C:\Program Files\Ludusavi\ludusavi.exe",
        ], c);
        Assert.Equal(@"C:\Users\n\scoop\shims\ludusavi.exe", LudusaviFinder.Find(c, p => p.Contains("scoop")));
        Assert.Null(LudusaviFinder.Find(c, _ => false));
        Assert.Contains("winget install -e --id mtkennerly.ludusavi", LudusaviFinder.HowToGet);
    }

    // ---- the service ----

    [Fact]
    public async Task A_Steam_game_is_asked_for_by_its_Steam_id_then_backed_up_under_Ludusavi_own_name()
    {
        _cli.Answers["find"] = new(0, Fixture("find.json"), "");
        _cli.Answers["backup"] = new(0, Fixture("backup.json"), "");
        var r = await Saves().BackupAsync(new SaveTitle("Hollow Knight (Steam)", "367520"));

        Assert.True(r.Ok);
        Assert.Equal("Hollow Knight (Steam): saves backed up (2 files, 1.2 MB)", r.Toast);
        Assert.Equal(["find --api --steam-id 367520", "backup --force --api Hollow Knight"], _cli.Calls);
    }

    [Fact]
    public async Task A_game_Ludusavi_cannot_find_is_asked_for_by_the_library_name()
    {
        _cli.Answers["backup"] = new(0, Fixture("unknown.json"), "");
        var r = (await Saves().BackupAsync(new SaveTitle("Not A Real Game")));
        Assert.False(r.Ok);
        Assert.Equal("Not A Real Game: the saves could not be backed up", r.Toast);
        Assert.Equal(["find --api --normalized Not A Real Game", "backup --force --api Not A Real Game"], _cli.Calls);
    }

    [Fact]
    public async Task It_never_runs_while_a_game_runs()
    {
        _gameRunning = true;
        var saves = Saves();
        var r = (await saves.BackupAsync(new SaveTitle("Hollow Knight")));
        Assert.False(r.Ok);
        Assert.Equal("Saves are backed up once the game has closed", r.Toast);
        Assert.False((await saves.RestoreAsync(new SaveTitle("Hollow Knight"), null)).Ok);
        Assert.Empty((await saves.ListAsync(new SaveTitle("Hollow Knight"))));
        Assert.Empty(_cli.Calls);
    }

    [Fact]
    public async Task Without_Ludusavi_nothing_runs_and_the_toast_says_so()
    {
        _exe = null;
        var saves = Saves();
        Assert.False(saves.Available);
        Assert.Equal("Ludusavi is not installed", (await saves.BackupAsync(new SaveTitle("Hollow Knight"))).Toast);
        Assert.Empty(_cli.Calls);
    }

    [Fact]
    public async Task Restore_names_the_chosen_backup_and_lists_come_back_by_date()
    {
        _cli.Answers["find"] = new(0, Fixture("find.json"), "");
        _cli.Answers["backups"] = new(0, Fixture("backups.json"), "");
        _cli.Answers["restore"] = new(0, Fixture("restore.json"), "");
        var saves = Saves();
        var list = (await saves.ListAsync(new SaveTitle("Hollow Knight", "367520")));
        Assert.Equal(2, list.Count);
        var r = (await saves.RestoreAsync(new SaveTitle("Hollow Knight", "367520"), list[1].Id));
        Assert.True(r.Ok);
        Assert.Equal("Hollow Knight: saves restored (1 file)", r.Toast);
        Assert.Contains("restore --force --api --backup backup-20261110T201500Z Hollow Knight", _cli.Calls);
    }

    [Fact]
    public async Task A_non_zero_exit_is_a_failure_and_stderr_is_logged()
    {
        var w = new FakeWorld();
        _cli.Answers["find"] = new(0, Fixture("find.json"), "");
        _cli.Answers["backup"] = new(2, Fixture("backup.json"), "warning: cloud sync is not configured");
        var r = (await Saves(w).BackupAsync(new SaveTitle("Hollow Knight")));
        Assert.False(r.Ok);
        Assert.Contains(w.LogLines(), l => l == "saves: ludusavi said (stderr): warning: cloud sync is not configured");
        Assert.Contains(w.LogLines(), l => l.Contains("Ludusavi ended with code 2"));
    }
}

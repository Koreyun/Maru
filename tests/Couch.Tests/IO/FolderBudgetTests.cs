using Couch.Core.IO;
using Couch.Core.Settings;

namespace Couch.Tests.IO;

/// <summary>Maru's own caches within a budget (Core FolderBudget): the oldest-used go first, never a kept one, leftovers always.</summary>
public sealed class FolderBudgetTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maru-budget-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 11, 20, 4, 0, 0, DateTimeKind.Utc);

    public FolderBudgetTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string File(string name, int kb, TimeSpan usedAgo)
    {
        string path = Path.Combine(_dir, name);
        System.IO.File.WriteAllBytes(path, new byte[kb * 1024]);
        System.IO.File.SetLastWriteTimeUtc(path, Now - usedAgo);
        return path;
    }

    [Fact]
    public void Over_the_budget_the_files_used_longest_ago_go_first_and_a_kept_one_stays()
    {
        string oldest = File("a.png", 40, TimeSpan.FromDays(9));
        string kept = File("b.png", 40, TimeSpan.FromDays(8)); // old, but shown now
        string middle = File("c.png", 40, TimeSpan.FromDays(2));
        string newest = File("d.png", 40, TimeSpan.FromMinutes(1));

        var removed = FolderBudget.Trim(_dir, budgetBytes: 100 * 1024, keep: [kept], utcNow: Now);

        Assert.Equal([oldest, middle], removed);
        Assert.True(System.IO.File.Exists(kept));
        Assert.True(System.IO.File.Exists(newest));
        Assert.Empty(FolderBudget.Trim(_dir, 100 * 1024, [kept], Now)); // within budget now: nothing more
    }

    [Fact]
    public void A_touched_file_counts_as_just_used()
    {
        string a = File("a.png", 60, TimeSpan.FromDays(9));
        string b = File("b.png", 60, TimeSpan.FromDays(1));
        FolderBudget.Touch(a, Now);
        Assert.Equal([b], FolderBudget.Trim(_dir, 80 * 1024, utcNow: Now));
    }

    [Fact]
    public void Half_written_leftovers_go_once_they_are_old_and_a_missing_folder_is_nothing()
    {
        string stale = File("x.png.tmp", 1, TimeSpan.FromHours(3));
        string fresh = File("y.jpg.part", 1, TimeSpan.FromMinutes(5)); // still being written, perhaps
        Assert.Equal([stale], FolderBudget.Trim(_dir, long.MaxValue, utcNow: Now));
        Assert.True(System.IO.File.Exists(fresh));
        Assert.Empty(FolderBudget.Trim(Path.Combine(_dir, "none"), 0));
    }

    [Fact]
    public void Only_the_folders_own_files_never_below_it()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        System.IO.File.WriteAllBytes(Path.Combine(_dir, "sub", "deep.png"), new byte[200 * 1024]);
        File("top.png", 10, TimeSpan.FromDays(1));
        FolderBudget.Trim(_dir, 0, utcNow: Now);
        Assert.True(System.IO.File.Exists(Path.Combine(_dir, "sub", "deep.png")));
    }

    [Fact]
    public void The_frosted_backdrops_have_a_named_budget_and_the_logs_a_file_limit()
    {
        Assert.Equal(200, TestPc.Settings.BlurCacheMb);
        Assert.Equal(32L * 1024 * 1024, Couch.Core.Logging.CouchLog.FileSizeLimitBytes);
    }
}

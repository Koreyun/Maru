using Couch.Core.IO;

namespace Couch.Tests.IO;

/// <summary>
/// settings.json and state.json are swapped in whole (bug hunt 2026-11-17): a write that was cut
/// short used to leave an empty file, read back as all defaults or "at the desk".
/// </summary>
public sealed class PhysicalFileSystemTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("maru-fs-test-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Writing_replaces_the_file_whole_and_leaves_nothing_beside_it()
    {
        var files = new PhysicalFileSystem();
        string path = Path.Combine(_dir, "settings.json");
        files.WriteAllText(path, "{ \"old\": 1 }");
        files.WriteAllText(path, "{ \"new\": 2 }");
        files.WriteAllBytes(Path.Combine(_dir, "desk.bin"), [1, 2, 3]);

        Assert.Equal("{ \"new\": 2 }", files.ReadAllText(path));
        Assert.Equal([1, 2, 3], files.ReadAllBytes(Path.Combine(_dir, "desk.bin")));
        Assert.Equal(["desk.bin", "settings.json"], Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void A_state_file_another_program_is_reading_is_still_replaced_like_2026_11_24()
    {
        // the owner's log 2026-11-24 23:13:33: "could not save state: Access to the path is denied."
        // Another process had state.json open (as File.ReadAllText opens it) while couch mode saved.
        var files = new PhysicalFileSystem();
        string path = Path.Combine(_dir, "state.json");
        files.WriteAllText(path, "{ \"Couch\": false }");

        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        // Let go a little after the save has begun (its file beside the real one is there), not a set time
        // from now: on a busy PC that ran past the tries. A thread of its own, so a full pool cannot hold it.
        var release = new Thread(() =>
        {
            SpinWait.SpinUntil(() => Directory.GetFiles(_dir, "state.json.*.tmp").Length > 0, TimeSpan.FromSeconds(30));
            Thread.Sleep(30);
            reader.Dispose();
        }) { Priority = ThreadPriority.Highest };
        release.Start();

        files.WriteAllText(path, "{ \"Couch\": true }");
        release.Join();

        Assert.Equal("{ \"Couch\": true }", files.ReadAllText(path));
    }

    [Fact]
    public void A_file_with_a_byte_order_mark_reads_as_before()
    {
        var files = new PhysicalFileSystem();
        string path = Path.Combine(_dir, "bom.json");
        File.WriteAllText(path, "{ \"name\": \"▶ Sinners\" }", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal("{ \"name\": \"▶ Sinners\" }", files.ReadAllText(path));
        File.WriteAllText(path, "{ \"a\": 1 }", System.Text.Encoding.Unicode);
        Assert.Equal("{ \"a\": 1 }", files.ReadAllText(path));
    }

    [Fact]
    public void A_missing_file_fails_at_once()
    {
        var files = new PhysicalFileSystem();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<FileNotFoundException>(() => files.ReadAllText(Path.Combine(_dir, "nothing.json")));
        Assert.True(watch.ElapsedMilliseconds < 500);
    }
}

namespace Couch.Core.IO;

/// <summary>
/// The few file operations Core needs. Faked in tests so no test touches the real disk
/// (and never the prototype's live files).
/// </summary>
public interface IFileSystem
{
    bool FileExists(string path);
    string ReadAllText(string path);
    void WriteAllText(string path, string contents);
    byte[] ReadAllBytes(string path);
    void WriteAllBytes(string path, byte[] contents);
    void Delete(string path);
    void CreateDirectory(string path);
}

/// <summary>The real disk, through System.IO (portable .NET, no Windows calls).</summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);
    public string ReadAllText(string path)
    {
        // As File.ReadAllText: UTF-8 unless a byte order mark says otherwise.
        using var reader = new StreamReader(new MemoryStream(ReadAllBytes(path)), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
    public void WriteAllText(string path, string contents) => Replace(path, tmp => File.WriteAllText(tmp, contents));

    /// <summary>
    /// Tried again for a moment when someone else holds the file (see <see cref="Retry"/>), and
    /// opened sharing everything, so this reader blocks other readers and writers as little as can be.
    /// </summary>
    public byte[] ReadAllBytes(string path) => Retry(() =>
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    });
    public void WriteAllBytes(string path, byte[] contents) => Replace(path, tmp => File.WriteAllBytes(tmp, contents));
    public void Delete(string path) => File.Delete(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    /// <summary>
    /// Writes beside the file, then swaps it in. File.WriteAllText empties the file first, so a
    /// crash or power cut mid-write left settings.json or state.json empty (read back as "all
    /// defaults" or "at the desk"), and another process reading at that moment saw the same.
    /// </summary>
    private static void Replace(string path, Action<string> write)
    {
        string tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            write(tmp);
            Retry(() => { File.Move(tmp, path, overwrite: true); return true; });
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>How long a file held by another process is waited for, in all (about 0.6 s).</summary>
    private static readonly int[] RetryWaitsMs = [20, 40, 80, 160, 300];

    /// <summary>
    /// A file another process has open (another maru-agent reading state.json, a virus scan, a
    /// backup) is refused for a moment: replacing it says "Access to the path is denied" (bug hunt
    /// 2026-12-09: "could not save state: Access to the path is denied" as couch mode started,
    /// 2026-11-24 23:13:33), reading it a sharing violation. Tried again a few times, about
    /// 0.6 s in all; a missing file or folder is not.
    /// </summary>
    private static T Retry<T>(Func<T> act)
    {
        for (int i = 0; ; i++)
        {
            try { return act(); }
            catch (Exception ex) when (i < RetryWaitsMs.Length && IsHeld(ex))
            {
                Thread.Sleep(RetryWaitsMs[i]);
            }
        }
    }

    private static bool IsHeld(Exception ex) =>
        ex is UnauthorizedAccessException
        || (ex is IOException and not FileNotFoundException and not DirectoryNotFoundException and not PathTooLongException);
}

using Couch.Core.IO;

namespace Couch.Tests.Fakes;

/// <summary>In-memory files, so no test touches the real disk. Thread-safe for the lock tests.</summary>
public sealed class FakeFileSystem : IFileSystem
{
    private readonly object _gate = new();
    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, byte[]> Binary { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Writes { get; } = [];
    public bool FailWrites { get; set; }

    /// <summary>Every read fails as a file another program holds does (a sharing violation).</summary>
    public bool FailReads { get; set; }

    /// <summary>The next this many text reads fail as a held file does, then reads work again (a scan that lets go).</summary>
    public int FailNextReads { get; set; }

    /// <summary>Reads of this one file fail as a held file does.</summary>
    public string? FailReadsOf { get; set; }

    public bool FileExists(string path) { lock (_gate) return Files.ContainsKey(path) || Binary.ContainsKey(path); }

    public string ReadAllText(string path)
    {
        lock (_gate)
        {
            if (FailReads || string.Equals(path, FailReadsOf, StringComparison.OrdinalIgnoreCase)) throw new IOException("The process cannot access the file because it is being used by another process.");
            if (FailNextReads > 0)
            {
                FailNextReads--;
                throw new IOException("The process cannot access the file because it is being used by another process.");
            }
            return Files.TryGetValue(path, out var text) ? text : throw new FileNotFoundException(path);
        }
    }

    public void WriteAllText(string path, string contents)
    {
        lock (_gate)
        {
            if (FailWrites) throw new IOException("disk is read only");
            Writes.Add(path);
            Files[path] = contents;
        }
    }

    public byte[] ReadAllBytes(string path)
    {
        lock (_gate) return Binary.TryGetValue(path, out var b) ? b : throw new FileNotFoundException(path);
    }

    public void WriteAllBytes(string path, byte[] contents)
    {
        lock (_gate)
        {
            if (FailWrites) throw new IOException("disk is read only");
            Writes.Add(path);
            Binary[path] = contents;
        }
    }

    public void Delete(string path) { lock (_gate) { Files.Remove(path); Binary.Remove(path); } }

    public void CreateDirectory(string path) { lock (_gate) Directories.Add(path); }
}

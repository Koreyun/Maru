namespace Couch.Core.IO;

/// <summary>Files kept in memory: screenshots and the shell's stand-ins when no data folder can be used. Thread-safe.</summary>
public sealed class MemoryFileSystem : IFileSystem
{
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

    public bool FileExists(string path) { lock (_gate) return _files.ContainsKey(path); }
    public string ReadAllText(string path) => System.Text.Encoding.UTF8.GetString(ReadAllBytes(path));
    public void WriteAllText(string path, string contents) => WriteAllBytes(path, System.Text.Encoding.UTF8.GetBytes(contents));
    public byte[] ReadAllBytes(string path) { lock (_gate) return _files.TryGetValue(path, out var b) ? b : throw new FileNotFoundException(path); }
    public void WriteAllBytes(string path, byte[] contents) { lock (_gate) _files[path] = contents; }
    public void Delete(string path) { lock (_gate) _files.Remove(path); }
    public void CreateDirectory(string path) { }
}

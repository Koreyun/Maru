using Couch.Library.Games;

namespace Couch.Library.Import;

/// <summary>
/// The read-only file access importers need. Faked in tests so no test reads a real store's
/// folders; the real one is <see cref="PhysicalLibraryFiles"/>.
/// </summary>
public interface ILibraryFiles
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string ReadAllText(string path);

    /// <summary>A binary file whole (Steam's appinfo.vdf).</summary>
    byte[] ReadAllBytes(string path);

    /// <summary>Files directly inside the folder matching a pattern such as "*.acf"; empty if the folder is missing.</summary>
    IReadOnlyList<string> Files(string directory, string pattern);

    /// <summary>Folders directly inside the folder; empty if it is missing.</summary>
    IReadOnlyList<string> Directories(string directory);

    /// <summary>
    /// The folder is there and its contents can be listed now. False when listing it fails (access
    /// refused while a store or an updater holds it): then <see cref="Files"/> and
    /// <see cref="Directories"/> read as empty, which is not the same as having nothing in it.
    /// </summary>
    bool CanList(string directory) => true;
}

public sealed class PhysicalLibraryFiles : ILibraryFiles
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);

    public string ReadAllText(string path)
    {
        // Stores may have their own files open for writing; share them.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public byte[] ReadAllBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream(stream.CanSeek ? (int)Math.Min(stream.Length, int.MaxValue) : 0);
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public IReadOnlyList<string> Files(string directory, string pattern)
    {
        try { return Directory.Exists(directory) ? Directory.GetFiles(directory, pattern) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public IReadOnlyList<string> Directories(string directory)
    {
        try { return Directory.Exists(directory) ? Directory.GetDirectories(directory) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public bool CanList(string directory)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
            e.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

public enum RegistryHive
{
    CurrentUser,
    LocalMachine,
}

/// <summary>Read-only registry access. Importers never write to the registry.</summary>
public interface IRegistryReader
{
    /// <summary>A string (or number, as text) value, or null if the key or value is missing.</summary>
    string? GetValue(RegistryHive hive, string key, string name);

    /// <summary>Names of the sub keys; empty if the key is missing.</summary>
    IReadOnlyList<string> SubKeys(RegistryHive hive, string key);
}

/// <summary>Used where there is no registry (and by tests that want an empty one).</summary>
public sealed class NoRegistry : IRegistryReader
{
    public string? GetValue(RegistryHive hive, string key, string name) => null;
    public IReadOnlyList<string> SubKeys(RegistryHive hive, string key) => [];
}

/// <summary>What one importer found. Problems are notes for the log, never exceptions.</summary>
public sealed record ImportResult(
    GameStore Store,
    bool StoreFound,
    IReadOnlyList<Game> Games,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Problems,
    bool Experimental = false)
{
    /// <summary>
    /// There is nothing of this store on the PC, and that was read for certain (GOG's list is empty, no
    /// game folder is set any more): its saved games are marked no longer installed. Without it the last
    /// GOG game uninstalled, or the last game folder taken out, left its games in the library for good.
    /// </summary>
    public bool NothingLeft { get; init; }

    /// <summary>
    /// Folders this importer was told to read but could not reach (a game folder on an unplugged
    /// drive). Games saved under them are kept as they are, never marked no longer installed.
    /// </summary>
    public IReadOnlyList<string> UnreachableRoots { get; init; } = [];

    /// <summary>
    /// Store ids whose own record was there but could not be read (Steam writing its manifest at that
    /// moment): kept as they are, like <see cref="UnreachableRoots"/>.
    /// </summary>
    public IReadOnlyList<string> UnreadIds { get; init; } = [];

    /// <summary>The store's list of places could not be read whole, so a game not found may be in one never looked in: none is marked gone.</summary>
    public bool Incomplete { get; init; }

    public static ImportResult NotInstalled(GameStore store, string note, bool experimental = false) =>
        new(store, false, [], [note], [], experimental);
}

/// <summary>Reads one store's installed games. Read only: never starts the store or changes its files.</summary>
public interface IGameImporter
{
    GameStore Store { get; }

    /// <summary>Not yet proven reliable: shown as experimental and switchable off.</summary>
    bool Experimental { get; }

    ImportResult Import();
}

internal static class PathText
{
    /// <summary>Forward slashes to backslashes, no trailing separator, so paths from different stores compare.</summary>
    public static string Normalize(string path)
    {
        string p = path.Trim().Trim('"').Replace('/', '\\');
        while (p.Length > 3 && p.EndsWith('\\')) p = p[..^1];
        return p;
    }

    public static string Join(string a, string b) => Normalize(a).TrimEnd('\\') + "\\" + b.Replace('/', '\\').TrimStart('\\');
}

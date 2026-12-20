namespace Couch.Core.IO;

/// <summary>
/// One folder to watch. <paramref name="Tag"/> says whose it is ("games", "films"), so a change
/// is looked at by the right library. <paramref name="Patterns"/> narrows to file names
/// ("*.acf"); empty means everything. With <paramref name="Subfolders"/> a change anywhere
/// below counts. <paramref name="Writes"/> also counts a file being written to (a film still
/// copying), not only files and folders appearing, going or being renamed.
/// </summary>
public sealed record FolderWatch(string Path, string Tag, bool Subfolders = false, IReadOnlyList<string>? Patterns = null, bool Writes = false)
{
    public bool Same(FolderWatch other) =>
        string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase) && Tag == other.Tag && Subfolders == other.Subfolders
        && Writes == other.Writes && (Patterns ?? []).SequenceEqual(other.Patterns ?? [], StringComparer.OrdinalIgnoreCase);

    public override string ToString() =>
        $"{Path} ({Tag}{(Subfolders ? ", with subfolders" : "")}{(Patterns is { Count: > 0 } p ? ", " + string.Join(" ", p) : "")})";
}

public enum FolderChangeKind
{
    /// <summary>Files or folders appeared, went, were renamed or written.</summary>
    Changed,
    /// <summary>More changed than Windows could tell one by one: look at everything.</summary>
    Overflow,
    /// <summary>The folder stopped answering (a drive unplugged, a share gone).</summary>
    Lost,
    /// <summary>A folder that could not be watched is there again.</summary>
    Reconnected,
}

/// <summary>
/// What changed in one watched folder since the last report: many changes close together come
/// as one (<paramref name="Count"/> of them), so a copy of a thousand files is one report, not a
/// thousand.
/// </summary>
public sealed record FolderChange(string Tag, string Folder, FolderChangeKind Kind, int Count = 1, string? Example = null);

/// <summary>
/// Tells when watched folders change (FileSystemWatcher in Platform.Windows, a fake in tests).
/// A folder that is missing or offline never throws: it is listed in <see cref="NotConnected"/>,
/// tried again now and then, and reported as <see cref="FolderChangeKind.Reconnected"/> once it
/// is back.
/// </summary>
public interface IFolderChanges : IDisposable
{
    /// <summary>Replaces what is watched; folders already watched the same way are kept as they are. Returns at once.</summary>
    void Watch(IReadOnlyList<FolderWatch> folders);

    /// <summary>The watched folders that cannot be watched now (missing, offline).</summary>
    IReadOnlyList<string> NotConnected { get; }

    /// <summary>Raised on a background thread.</summary>
    event Action<FolderChange>? Changed;
}

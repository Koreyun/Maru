namespace Couch.Media.Scanning;

/// <summary>One file found under a media folder: what the incremental rescan compares.</summary>
public sealed record MediaFileInfo(string Path, long Size, DateTime LastWriteUtc);

/// <summary>
/// The read-only folder walking the media scanner needs. Faked in tests so no test walks the
/// real disk. Media folders are only ever read: Couch never renames, moves or deletes a film.
/// </summary>
public interface IMediaFileSystem
{
    bool DirectoryExists(string path);

    bool FileExists(string path);

    /// <summary>
    /// Whether a folder that exists can actually be listed: false for a folder whose access is
    /// denied, or a junction to a disk that is off. Files the scan did not see under such a folder
    /// are kept, not removed. A fake without the notion says yes whenever the folder exists.
    /// </summary>
    bool CanList(string path) => DirectoryExists(path);

    /// <summary>Every file under <paramref name="root"/>, recursively. Unreadable folders are skipped.</summary>
    IEnumerable<MediaFileInfo> EnumerateFiles(string root);

    /// <summary>
    /// A small text file's contents (a .nfo beside a film), or null when it is missing, too big
    /// or unreadable. Read only, like everything else here. A fake without files answers null.
    /// </summary>
    string? ReadText(string path) => null;
}

/// <summary>The real disk, through System.IO.</summary>
public sealed class PhysicalMediaFileSystem : IMediaFileSystem
{
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        // Hidden and system folders hold thumbnails caches, $RECYCLE.BIN and the like.
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        ReturnSpecialDirectories = false,
    };

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public bool FileExists(string path) => File.Exists(path);

    public bool CanList(string path)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            e.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// <summary>The largest .nfo read: Kodi's own run to a few kilobytes; anything bigger is not one.</summary>
    public const long MaxTextBytes = 256 * 1024;

    public string? ReadText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length <= MaxTextBytes ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public IEnumerable<MediaFileInfo> EnumerateFiles(string root)
    {
        foreach (var info in new DirectoryInfo(root).EnumerateFiles("*", Options))
        {
            yield return new MediaFileInfo(info.FullName, info.Length, info.LastWriteTimeUtc);
        }
    }
}

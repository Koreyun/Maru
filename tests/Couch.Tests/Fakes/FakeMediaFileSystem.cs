using Couch.Media.Scanning;

namespace Couch.Tests.Fakes;

/// <summary>An in-memory folder tree for the media scanner.</summary>
public sealed class FakeMediaFileSystem : IMediaFileSystem
{
    public static readonly DateTime T0 = new(2026, 11, 1, 20, 0, 0, DateTimeKind.Utc);

    public Dictionary<string, MediaFileInfo> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Offline { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Folders that exist but cannot be listed (access denied, a junction to a disk that is off):
    /// the walk skips their files, and <see cref="FileExists"/> cannot see them either.
    /// </summary>
    public HashSet<string> Unlistable { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FakeMediaFileSystem Add(string path, long size = 1_000_000, DateTime? written = null)
    {
        Files[path] = new MediaFileInfo(path, size, written ?? T0);
        return this;
    }

    public bool DirectoryExists(string path) =>
        Unlistable.Contains(path)
        || (!Offline.Contains(path) && !Hidden(path) && Files.Keys.Any(f => f.StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)));

    public bool FileExists(string path) => Files.ContainsKey(path) && !Hidden(path);

    public bool CanList(string path) => DirectoryExists(path) && !Unlistable.Contains(path);

    /// <summary>The contents of text files (a .nfo); a file added without text reads as empty.</summary>
    public Dictionary<string, string> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FakeMediaFileSystem AddText(string path, string text)
    {
        Add(path, text.Length);
        Texts[path] = text;
        return this;
    }

    public string? ReadText(string path) => Files.ContainsKey(path) ? Texts.GetValueOrDefault(path, "") : null;

    public IEnumerable<MediaFileInfo> EnumerateFiles(string root) =>
        Files.Values.Where(f => f.Path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) && !Hidden(f.Path)).ToList();

    private bool Hidden(string path) =>
        Unlistable.Any(u => path.StartsWith(u.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
}

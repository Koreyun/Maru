namespace Couch.Media.Scanning;

/// <summary>Which files count as video. The common subset of Kodi's video extension list.</summary>
public static class VideoFiles
{
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".mts", ".mpg", ".mpeg",
        ".webm", ".flv", ".vob", ".divx", ".ogm", ".ogv", ".3gp", ".asf", ".rmvb", ".mk3d",
    };

    public static bool IsVideo(string path) => Extensions.Contains(Path.GetExtension(path));
}

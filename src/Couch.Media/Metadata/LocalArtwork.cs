using Couch.Media.Parsing;
using Couch.Media.Scanning;

namespace Couch.Media.Metadata;

public sealed record Artwork(string? Poster, string? Fanart);

/// <summary>
/// Artwork that sits next to the video files, in the names Kodi, Plex and Jellyfin write:
/// "Alien (1979)-poster.jpg", "poster.jpg", "folder.jpg", "fanart.jpg", "season01-poster.jpg",
/// "Severance S01E01-thumb.jpg". Local artwork wins over downloaded artwork, as in Kodi.
/// </summary>
public static class LocalArtwork
{
    private static readonly string[] ImageExtensions = [".jpg", ".png", ".jpeg", ".webp"];

    /// <param name="ownFolder">The film is the only one in its folder, so "poster.jpg" there is its poster.</param>
    public static Artwork ForFilm(IMediaFileSystem files, string videoPath, bool ownFolder)
    {
        string dir = Path.GetDirectoryName(videoPath) ?? "";
        string full = Path.GetFileNameWithoutExtension(videoPath);
        string[] names = FilenameParser.SharedName(full) is { } shared ? [full, shared] : [full];
        string[] posterNames = [.. names.SelectMany(n => new[] { $"{n}-poster", $"{n}.poster" }), .. ownFolder ? ["poster", "folder", "cover", "movie"] : names];
        string[] fanartNames = [.. names.SelectMany(n => new[] { $"{n}-fanart", $"{n}.fanart" }), .. ownFolder ? new[] { "fanart", "backdrop", "background" } : []];
        return new Artwork(First(files, dir, posterNames), First(files, dir, fanartNames));
    }

    /// <summary>The show's folder: the folder above a season folder, or the episode's own folder.</summary>
    public static string ShowFolder(string episodePath)
    {
        string dir = Path.GetDirectoryName(episodePath) ?? "";
        return FilenameParser.SeasonOf(Path.GetFileName(dir)) is not null ? Path.GetDirectoryName(dir) ?? dir : dir;
    }

    public static Artwork ForShow(IMediaFileSystem files, string showFolder) =>
        new(First(files, showFolder, ["poster", "folder", "cover", "show"]), First(files, showFolder, ["fanart", "backdrop", "background"]));

    public static string? SeasonPoster(IMediaFileSystem files, string episodePath, int season)
    {
        string show = ShowFolder(episodePath);
        string own = season == 0 ? "season-specials-poster" : $"season{season:00}-poster";
        if (First(files, show, [own, season == 0 ? "season00-poster" : $"season{season}-poster"]) is { } p) return p;
        string dir = Path.GetDirectoryName(episodePath) ?? "";
        return string.Equals(dir, show, StringComparison.OrdinalIgnoreCase) ? null : First(files, dir, ["poster", "folder", "cover"]);
    }

    public static string? EpisodeThumb(IMediaFileSystem files, string episodePath)
    {
        string dir = Path.GetDirectoryName(episodePath) ?? "";
        string name = Path.GetFileNameWithoutExtension(episodePath);
        return First(files, dir, [$"{name}-thumb", name]);
    }

    private static string? First(IMediaFileSystem files, string dir, string[] names)
    {
        foreach (var n in names)
        foreach (var ext in ImageExtensions)
        {
            string p = Path.Combine(dir, n + ext);
            if (files.FileExists(p)) return p;
        }
        return null;
    }
}

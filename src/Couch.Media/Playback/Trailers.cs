using System.Text.RegularExpressions;
using Couch.Media.Scanning;

namespace Couch.Media.Playback;

/// <summary>
/// A film's own trailer, as Kodi finds it: a video named like the film with "-trailer" on the
/// end, beside it ("Alien (1979).mkv" and "Alien (1979)-trailer.mp4"; Plex's "Alien (1979) -
/// trailer.mkv" too). The scan leaves such files out of the library (FilenameParser's extras
/// rule), so the film page asks here. Only reads the folder; nothing is ever moved or renamed.
/// </summary>
public static class Trailers
{
    // A stacked film's parts share one trailer: "Film cd1" and "Film - part 2" look for "Film-trailer".
    private static readonly Regex StackPart = new(@"[ _.-]+(?:cd|dvd|disc|disk|part|pt)[ _.-]*\d{1,2}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TrailerEnd = new(@"^[ ._]*-[ ._]*trailer$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The trailer beside any of the film's files, or null.</summary>
    /// <param name="filesIn">The files in one folder (full paths); not recursive.</param>
    public static string? Find(IReadOnlyList<string> filmPaths, Func<string, IEnumerable<string>> filesIn)
    {
        foreach (var group in filmPaths.Where(p => p.Length > 0).GroupBy(p => Path.GetDirectoryName(p) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var names = group.Select(p => Path.GetFileNameWithoutExtension(p))
                .SelectMany(n => new[] { n, StackPart.Replace(n, "") })
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            IEnumerable<string> files;
            try { files = filesIn(group.Key).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var found = files
                .Where(VideoFiles.IsVideo)
                .Where(f => !group.Contains(f, StringComparer.OrdinalIgnoreCase))
                .Where(f => IsTrailerOf(Path.GetFileNameWithoutExtension(f), names))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (found is not null) return found;
        }
        return null;
    }

    private static bool IsTrailerOf(string name, IReadOnlyList<string> filmNames) =>
        filmNames.Any(film => name.StartsWith(film, StringComparison.OrdinalIgnoreCase) && TrailerEnd.IsMatch(name[film.Length..]));

    /// <summary>The real folder listing for <see cref="Find"/>: only names that could be a trailer are read.</summary>
    public static IEnumerable<string> OnDisk(string folder) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*trailer*", SearchOption.TopDirectoryOnly) : [];
}

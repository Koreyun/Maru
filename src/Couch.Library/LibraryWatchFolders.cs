using Couch.Core.Browse;
using Couch.Core.IO;
using Couch.Library.Import;

namespace Couch.Library;

/// <summary>
/// Which folders tell that the games changed (LibraryAutoRefresh watches them): each Steam
/// library's steamapps folder, for its appmanifest_*.acf files (a game installed, updated or
/// uninstalled) and libraryfolders.vdf (a library added or removed); and each of the GameFolders,
/// with its subfolders, for game folders copied in, removed or renamed. Read only, like the scan.
/// </summary>
public static class LibraryWatchFolders
{
    public static readonly IReadOnlyList<string> SteamPatterns = ["appmanifest_*.acf", "libraryfolders.vdf"];

    public static IReadOnlyList<FolderWatch> ForGames(ILibraryFiles files, IRegistryReader registry, LibraryScanOptions options)
    {
        string tag = LibraryAutoRefresh.TagOf(LibraryPart.Games);
        var list = new List<FolderWatch>();
        void Add(FolderWatch w)
        {
            if (!list.Any(x => string.Equals(x.Path, w.Path, StringComparison.OrdinalIgnoreCase))) list.Add(w);
        }
        if (options.ImportSteam && new SteamImporter(files, registry, options.Steam).FindSteam() is { } steam)
        {
            foreach (var library in SteamLibraries(files, steam))
                Add(new FolderWatch(PathText.Join(library, "steamapps"), tag, Patterns: SteamPatterns, Writes: true));
        }
        foreach (var folder in options.GameFolders.Where(f => !string.IsNullOrWhiteSpace(f)))
            Add(new FolderWatch(PathText.Normalize(Environment.ExpandEnvironmentVariables(folder)), tag, Subfolders: true));
        return list;
    }

    /// <summary>
    /// The media folders, with their subfolders, files being written included (a film still
    /// copying). With <paramref name="skipShares"/> the network shares are left out: Windows'
    /// change notifications over SMB are unreliable, so they are looked at on a timer instead
    /// (setting WatchSharesByTimer, <see cref="SharesIn"/>).
    /// </summary>
    public static IReadOnlyList<FolderWatch> ForFilms(IEnumerable<string> mediaFolders, Func<string, bool>? skipShares = null)
    {
        string tag = LibraryAutoRefresh.TagOf(LibraryPart.Films);
        return [.. Folders(mediaFolders)
            .Where(f => skipShares is null || !skipShares(f))
            .Select(f => new FolderWatch(f, tag, Subfolders: true, Writes: true))];
    }

    /// <summary>The media folders that are on network shares (<paramref name="isShare"/>: Core ShareRules.IsShare).</summary>
    public static IReadOnlyList<string> SharesIn(IEnumerable<string> mediaFolders, Func<string, bool> isShare) =>
        [.. Folders(mediaFolders).Where(isShare)];

    private static IEnumerable<string> Folders(IEnumerable<string> mediaFolders) =>
        mediaFolders.Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => PathText.Normalize(Environment.ExpandEnvironmentVariables(f)))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Steam's own folder and every library libraryfolders.vdf lists (the scan's own reading of it).</summary>
    private static IEnumerable<string> SteamLibraries(ILibraryFiles files, string steam)
    {
        yield return steam;
        string? file = new[] { PathText.Join(steam, @"steamapps\libraryfolders.vdf"), PathText.Join(steam, @"config\libraryfolders.vdf") }
            .FirstOrDefault(files.FileExists);
        if (file is null) yield break;
        IReadOnlyList<(string Path, IReadOnlyList<string> Apps)> folders;
        try { folders = SteamImporter.ParseLibraryFolders(files.ReadAllText(file), out _); }
        catch (Exception) { yield break; }
        foreach (var (path, _) in folders) yield return PathText.Normalize(path);
    }
}

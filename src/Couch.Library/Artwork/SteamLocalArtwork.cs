using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Library.Artwork;

/// <summary>
/// The images Steam's own client has already downloaded, in &lt;Steam&gt;\appcache\librarycache.
/// Current Steam keeps one folder per app (librarycache\440\library_600x900.jpg, sometimes in
/// a sub folder named by a hash); older Steam kept flat files (librarycache\440_library_600x900.jpg).
/// Both are read. Only Steam games, only files on this PC.
/// </summary>
public sealed class SteamLocalArtwork : IArtworkProvider
{
    private readonly ILibraryFiles _files;
    private readonly string? _cache;

    /// <param name="steamPath">The Steam folder (SteamImporter.FindSteam), or null if Steam is not installed.</param>
    public SteamLocalArtwork(ILibraryFiles files, string? steamPath)
    {
        _files = files;
        _cache = steamPath is null ? null : PathText.Join(steamPath, @"appcache\librarycache");
    }

    public string Name => "Steam library cache";
    public bool IsLocal => true;
    public bool IsAvailable => _cache is not null;

    public Task<GameArtwork?> FindAsync(Game game, CancellationToken cancel = default) =>
        Task.FromResult(game.Store == GameStore.Steam ? Find(game.StoreId) : null);

    public GameArtwork? Find(string appId)
    {
        if (_cache is null || !_files.DirectoryExists(_cache)) return null;
        string folder = PathText.Join(_cache, appId);
        var inFolder = new List<string>();
        if (_files.DirectoryExists(folder))
        {
            inFolder.AddRange(_files.Files(folder, "*"));
            foreach (var sub in _files.Directories(folder)) inFolder.AddRange(_files.Files(sub, "*"));
        }
        string? New(string fileName) => inFolder.FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase));
        string? Old(string suffix)
        {
            string path = PathText.Join(_cache, appId + "_" + suffix);
            return _files.FileExists(path) ? path : null;
        }
        // The app's icon is a small .jpg named by its 40-character hash.
        string? icon = inFolder.FirstOrDefault(f =>
            Path.GetExtension(f).Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileNameWithoutExtension(f) is { Length: 40 } stem && stem.All(Uri.IsHexDigit));

        var art = new GameArtwork(
            Cover: New("library_600x900.jpg") ?? New("library_capsule.jpg") ?? Old("library_600x900.jpg"),
            Hero: New("library_hero.jpg") ?? Old("library_hero.jpg"),
            Logo: New("logo.png") ?? Old("logo.png"),
            Icon: icon ?? Old("icon.jpg"),
            Header: New("header.jpg") ?? Old("header.jpg"));
        return art.IsEmpty ? null : art;
    }
}

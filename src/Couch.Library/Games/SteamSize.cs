using Couch.Library.Import;

namespace Couch.Library.Games;

/// <summary>
/// How much room an installed Steam game takes, as Steam itself wrote it in the game's own
/// appmanifest_*.acf ("SizeOnDisk"): one small file read, never a walk through the game's folder.
/// Null for the other stores, a game that is not installed, or a manifest that does not say.
/// </summary>
public static class SteamSize
{
    public static long? OnDisk(Game game, ILibraryFiles files)
    {
        if (game is not { Store: GameStore.Steam, Installed: true, InstallDirectory: { Length: > 0 } dir }) return null;
        if (game.StoreId.Length == 0 || !game.StoreId.All(char.IsAsciiDigit)) return null;
        // <library>\steamapps\common\<game>
        if (Path.GetDirectoryName(Path.GetDirectoryName(dir.Replace('/', '\\').TrimEnd('\\'))) is not { Length: > 0 } steamapps) return null;
        string file = PathText.Join(steamapps, $"appmanifest_{game.StoreId}.acf");
        try
        {
            if (!files.FileExists(file)) return null;
            return KeyValues.Parse(files.ReadAllText(file)).Root["AppState"]?.GetLong("SizeOnDisk") is > 0 and var size ? size : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

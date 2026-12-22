using System.Collections.Generic;
using System.Linq;
using Couch.Media.Plex;
using Couch.Shell.Pages.Media;

namespace Couch.Shell.Pages.Plex;

/// <summary>
/// Up next's Plex shelf: a tile per server the signed-in account can use, its own first; each opens
/// that server's films and shows on the same Watch page. Only while they are not in Watch itself
/// (setting PlexInWatch off, or the first list still being read), and never while signed out
/// (Settings › Plex signs in, and opens a server's own page).
/// </summary>
public static class PlexRow
{
    public const string Title = "Plex";

    public static IReadOnlyList<MediaTileItem> Tiles() => Tiles(PlexAccount.Current);

    public static IReadOnlyList<MediaTileItem> Tiles(PlexAccount? account) =>
        account is { SignedIn: true } ? [.. account.Servers.Select(Tile)] : [];

    public static MediaTileItem Tile(PlexServer server)
    {
        string whose = Whose(server);
        return new MediaTileItem(MediaTileKind.Plex, 0, server.Name, whose, null, null, false)
        {
            Target = new OpenPlex(server.MachineId),
            HeroDetails = "Plex · " + whose,
            HeroOverview = "Films and shows from this Plex server, played right here. Where you stop is kept on the server, so its other apps pick up there too.",
        };
    }

    /// <summary>"Your server", "Shared by Sam", or "Shared with you".</summary>
    public static string Whose(PlexServer server) =>
        server.Owned ? "Your server" : server.OwnerName is { Length: > 0 } owner ? $"Shared by {owner}" : "Shared with you";

    /// <summary>Changes when the row would: the Watch page builds again then.</summary>
    public static object Stamp() => PlexAccount.Current is { SignedIn: true } a
        ? string.Join("|", a.Servers.Select(s => s.MachineId + s.Name))
        : "";
}

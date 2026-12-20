namespace Couch.Library.Games;

public enum GameLinkKind { Store, PcGamingWiki, HowLongToBeat }

/// <summary>One page about a game: what the sheet calls it and its address.</summary>
public sealed record GameLink(GameLinkKind Kind, string Label, string Url);

/// <summary>
/// Pages about a game, for "Open on your phone" (X on a game's details): its store page, its
/// PCGamingWiki page (fixes and settings, for when it misbehaves) and HowLongToBeat. The TV has no
/// browser, so they are shown as QR codes and nothing ever opens on the TV. A Steam game goes
/// straight to its page (by app id); other stores and the two sites get a search for its name.
/// Pure: tested without a network.
/// </summary>
public static class GameLinks
{
    public static IReadOnlyList<GameLink> For(Game game)
    {
        var list = new List<GameLink>();
        if (StorePage(game) is { } store) list.Add(new(GameLinkKind.Store, StoreLabel(game.Store), store));
        list.Add(new(GameLinkKind.PcGamingWiki, "PCGamingWiki", PcGamingWiki(game)));
        list.Add(new(GameLinkKind.HowLongToBeat, "HowLongToBeat", "https://howlongtobeat.com/?q=" + Query(game.Name)));
        return list;
    }

    /// <summary>The store's own page, or a search on it; null for folder and manual games (no store).</summary>
    public static string? StorePage(Game game) => game.Store switch
    {
        GameStore.Steam when IsSteamAppId(game.StoreId) => $"https://store.steampowered.com/app/{game.StoreId}/",
        GameStore.Steam => "https://store.steampowered.com/search/?term=" + Query(game.Name),
        GameStore.Epic => "https://store.epicgames.com/browse?q=" + Query(game.Name),
        GameStore.Gog => "https://www.gog.com/en/games?query=" + Query(game.Name),
        GameStore.Xbox => "https://www.xbox.com/search?q=" + Query(game.Name),
        _ => null,
    };

    /// <summary>PCGamingWiki's own redirect for a Steam app id (it lands on the game's article), else its search.</summary>
    public static string PcGamingWiki(Game game) =>
        game.Store == GameStore.Steam && IsSteamAppId(game.StoreId)
            ? "https://www.pcgamingwiki.com/api/appid.php?appid=" + game.StoreId
            : "https://www.pcgamingwiki.com/w/index.php?search=" + Query(game.Name);

    public static string StoreLabel(GameStore store) => store switch
    {
        GameStore.Steam => "Steam store page",
        GameStore.Epic => "Epic store page",
        GameStore.Gog => "GOG store page",
        GameStore.Xbox => "Xbox store page",
        _ => "Store page",
    };

    private static bool IsSteamAppId(string id) => id.Length is > 0 and <= 10 && id.All(char.IsAsciiDigit);

    // ™ and ® help no search; spaces as %20, everything else escaped.
    private static string Query(string name) => Uri.EscapeDataString(name.Replace("™", "").Replace("®", "").Trim());
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Couch.Library.Games;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// How the games screens say things: play time, last played, store names, the details line.
/// Pure, so the wording is tested once and every screen says it the same way.
/// </summary>
public static class GameText
{
    private static readonly CultureInfo Dates = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>
    /// The favourite and hide choices, in the same words on the details page's buttons and in X's
    /// options. The page said "Remove favourite", "Hide game" and "Show in library" where X said
    /// "Remove from favourites", "Hide from the library" and "Show in the library" for the same
    /// thing. The page's short words win: the sheet's longer
    /// ones pushed the page's row of buttons past the safe area. For a game both a favourite and
    /// hidden, "Remove from favourites" beside "Show in the library" was past it even at Standard
    /// text, and "Show in library" already at Larger: so "Remove favourite", and "Show game" as "Hide
    /// game"'s pair.
    /// </summary>
    public const string AddFavourite = "Add to favourites", RemoveFavourite = "Remove favourite",
        Hide = "Hide game", Unhide = "Show game";

    public static string FavouriteChoice(bool favourite) => favourite ? RemoveFavourite : AddFavourite;

    public static string HideChoice(bool hidden) => hidden ? Unhide : Hide;

    public static string Store(GameStore store) => store switch
    {
        GameStore.Steam => "Steam",
        GameStore.Epic => "Epic Games",
        GameStore.Gog => "GOG",
        GameStore.Xbox => "Xbox",
        GameStore.Folder => "PC",
        _ => "Added by you",
    };

    /// <summary>"Not played yet", "12 minutes", "1 hour", "14 hours", "1,300 hours" (thousands
    /// separated).</summary>
    public static string PlayTime(TimeSpan time)
    {
        if (time < TimeSpan.FromMinutes(1)) return "Not played yet";
        if (time < TimeSpan.FromHours(1))
        {
            int m = (int)time.TotalMinutes;
            return m == 1 ? "1 minute" : $"{m} minutes";
        }
        int h = (int)time.TotalHours;
        return h == 1 ? "1 hour" : h.ToString("N0", Dates) + " hours";
    }

    /// <summary>"Today", "Yesterday", "3 days ago", "4 March", "4 March 2024", or "Never" — by local
    /// calendar days.</summary>
    public static string LastPlayed(DateTime? lastPlayedUtc, DateTime nowUtc, TimeZoneInfo? zone = null)
    {
        if (lastPlayedUtc is not { } last) return "Never";
        zone ??= TimeZoneInfo.Local;
        var then = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(last, DateTimeKind.Utc), zone).Date;
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone).Date;
        int days = (today - then).Days;
        if (days <= 0) return "Today";
        if (days == 1) return "Yesterday";
        if (days < 7) return $"{days} days ago";
        return then.Year == today.Year ? then.ToString("d MMMM", Dates) : then.ToString("d MMMM yyyy", Dates);
    }

    /// <summary>A plain date, "3 March 2026".</summary>
    public static string Date(DateTime utc, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone ?? TimeZoneInfo.Local).ToString("d MMMM yyyy", Dates);

    /// <summary>
    /// The meta line with a game's name on the top shelf and the details page, in sentence case
    /// like every other sentence on screen: "Steam · Played 2 days ago · 1,300 hours".
    /// </summary>
    public static string Details(Game game, DateTime nowUtc, TimeZoneInfo? zone = null)
    {
        // A game found in a folder has no store to name: the line starts with what is known.
        var parts = new List<string>();
        if (game.Store != GameStore.Folder) parts.Add(Store(game.Store));

        if (game.LastPlayedUtc is not null)
        {
            // "Played yesterday", "Played 3 days ago", but "Played 12 March 2025": only the first letter drops.
            string when = LastPlayed(game.LastPlayedUtc, nowUtc, zone);
            parts.Add("Played " + char.ToLowerInvariant(when[0]) + when[1..]);
        }
        if (game.TotalPlayTime >= TimeSpan.FromMinutes(1)) parts.Add(PlayTime(game.TotalPlayTime));
        if (game.Favourite) parts.Add("Favourite");
        if (game.IsHidden) parts.Add("Hidden");
        return string.Join(" · ", parts);
    }

    /// <summary>The small line under a tile's title in the grid: what sets this game apart, or
    /// nothing.</summary>
    public static string? TileSubtitle(Game game)
    {
        if (game.IsHidden) return "Hidden";
        if (game.Favourite) return "Favourite";
        return game.TotalPlayTime >= TimeSpan.FromMinutes(1) ? PlayTime(game.TotalPlayTime) : null;
    }

    /// <summary>"Recently played", "A to Z", "Most played", "Recently added", "Your rating": the sort
    /// chip and its sheet.</summary>
    public static string SortName(GameSortOrder sort) => sort switch
    {
        GameSortOrder.Recent => "Recently played",
        GameSortOrder.MostPlayed => "Most played",
        GameSortOrder.RecentlyAdded => "Recently added",
        GameSortOrder.Rating => "Your rating",
        _ => "A to Z",
    };

    /// <summary>"10 December 2020", or just "2020" when the store gave only a year; null when
    /// unknown.</summary>
    public static string? Released(GameInfo info) =>
        info.Released is { } d ? d.ToString("d MMMM yyyy", Dates)
        : info.ReleaseYear is { } y ? y.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>Genres in a meta line; more would crowd it.</summary>
    public const int MaxLineGenres = 2;

    /// <summary>
    /// What the game is, in one calm line: "2020 · RPG, Action · CD PROJEKT RED". Null when the
    /// store said nothing about it (no year, genre or developer).
    /// </summary>
    public static string? InfoLine(Game game)
    {
        var parts = new List<string>();
        if ((game.Info.ReleaseYear ?? game.Info.Released?.Year) is { } y) parts.Add(y.ToString(CultureInfo.InvariantCulture));
        var genres = game.Genres.Where(g => !GameKind.SoftwareGenres.Contains(g)).Take(MaxLineGenres).ToList();
        if (genres.Count > 0) parts.Add(string.Join(", ", genres));
        if (game.Info.Developer is { } dev) parts.Add(dev);
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>
    /// The line under the name on the game's own page: what it is, who made it, when, and how long it
    /// was played ("RPG, Action · CD PROJEKT RED · 2020 · 120 hours", "Action · Capcom · 2026 · not started").
    /// </summary>
    public static string PageLine(Game game)
    {
        var parts = new List<string>();
        var genres = game.Genres.Where(g => !GameKind.SoftwareGenres.Contains(g)).Take(MaxLineGenres).ToList();
        if (genres.Count > 0) parts.Add(string.Join(", ", genres));
        if (game.Info.Developer is { } dev) parts.Add(dev);
        if ((game.Info.ReleaseYear ?? game.Info.Released?.Year) is { } y) parts.Add(y.ToString(CultureInfo.InvariantCulture));
        parts.Add(game.TotalPlayTime >= TimeSpan.FromMinutes(1) ? PlayTime(game.TotalPlayTime) : parts.Count > 0 ? "not started" : "Not started");
        return string.Join(" · ", parts);
    }

    /// <summary>"104 GB", "640 MB": a whole number, as it is read from the sofa.</summary>
    public static string Size(long bytes) => bytes >= 1L << 30
        ? (bytes / (double)(1L << 30)).ToString(bytes < 10L << 30 ? "0.#" : "0", CultureInfo.InvariantCulture) + " GB"
        : Math.Max(1, bytes >> 20).ToString(CultureInfo.InvariantCulture) + " MB";

    /// <summary>What the Steam store says about controllers ("Full support", "Partial support"); null when it says nothing.</summary>
    public static string? ControllerSupport(Game game) =>
        game.Info.Categories is not { } all ? null
        : all.Any(c => c.Equals("Full controller support", StringComparison.OrdinalIgnoreCase)) ? "Full support"
        : all.Any(c => c.Equals("Partial controller support", StringComparison.OrdinalIgnoreCase)) ? "Partial support"
        : null;

    /// <summary>True when every one of these genres is already in the game's
    /// <see cref="InfoLine"/>.</summary>
    public static bool LineSaysGenres(Game game, IEnumerable<string> genres)
    {
        var said = game.Genres.Where(g => !GameKind.SoftwareGenres.Contains(g)).Take(MaxLineGenres).ToHashSet(StringComparer.Ordinal);
        return genres.All(said.Contains);
    }

    /// <summary>
    /// The shelf's one meta line for a game: what it is (<see cref="InfoLine"/>) and how much it
    /// was played ("2020 · RPG · CD PROJEKT RED · 120 hours"); without any store details, the
    /// store and when it was last played, as before ("Steam · Played 2 days ago · 1,300 hours").
    /// </summary>
    public static string ShelfLine(Game game, DateTime nowUtc, TimeZoneInfo? zone = null)
    {
        if (InfoLine(game) is not { } info) return Details(game, nowUtc, zone);
        return game.TotalPlayTime >= TimeSpan.FromMinutes(1) ? info + " · " + PlayTime(game.TotalPlayTime) : info;
    }

    /// <summary>"Steam", "Epic Games", "Game folders": a store row's title in the Games space.</summary>
    public static string StoreRow(GameStore store) => store switch
    {
        GameStore.Folder => "Game folders",
        GameStore.Manual => "Added by you",
        _ => Store(store),
    };
}

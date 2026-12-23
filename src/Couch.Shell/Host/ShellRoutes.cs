using System;
using System.Collections.Generic;
using Avalonia.Controls;

namespace Couch.Shell.Host;

/// <summary>Builds a page for a route. The argument is whatever the caller passed to Navigate (a game id, say).</summary>
public delegate Control PageFactory(ShellHost host, object? argument);

/// <summary>
/// The shell's pages by name. A screen registers itself with one line in
/// <see cref="PageRegistrations.AddAll"/>; anything can then open it with
/// <c>ShellHost.Navigate(ShellRoutes.Media)</c>. A route nobody has registered yet opens a
/// placeholder page, so entry points can exist before their screens do.
/// </summary>
public sealed class ShellRoutes
{
    // The known route names. Add a constant here when a new screen gets an entry point.
    public const string Home = "home";
    /// <summary>The Games space: a shelf and rows (continue, recent, favourites, collections, installed, stores, genres).</summary>
    public const string Games = "games";
    /// <summary>Every game as a grid with the sort and filter chips; the argument may be a Couch.Library.Games.GameView.</summary>
    public const string GameGrid = "games/all";
    public const string GameDetails = "games/details";
    /// <summary>The Watch space (films and shows): a poster-led shelf and rows.</summary>
    public const string Media = "media";
    /// <summary>Every film as a grid (the Films tab).</summary>
    public const string Films = "media/films";
    /// <summary>Every show as a grid (the Shows tab).</summary>
    public const string Shows = "media/shows";
    /// <summary>Music: what plays in Spotify, its controls, and shelves of playlists and albums (Pages/Music).</summary>
    public const string Music = "music";
    /// <summary>Search inside Music: songs, albums, artists and playlists on Spotify (Y there).</summary>
    public const string MusicSearch = "music/search";
    public const string Search = "search";
    public const string Settings = "settings";
    public const string Setup = "setup";
    public const string About = "about";
    public const string ApiKeys = "settings/keys";
    /// <summary>An error screen; the argument is a Couch.Core.Support.CouchErrorKind or CouchError.</summary>
    public const string Error = "error";
    /// <summary>Play stats: this week, this year, the most played and the months.</summary>
    public const string Stats = "stats";
    /// <summary>"Your year": the recap's full-screen cards.</summary>
    public const string Recap = "stats/recap";

    private readonly Dictionary<string, PageFactory> _pages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds (or replaces) a route. Returns this, so registrations can be chained.</summary>
    public ShellRoutes Add(string route, PageFactory factory)
    {
        _pages[route] = factory;
        return this;
    }

    public bool Has(string route) => _pages.ContainsKey(route);

    public bool TryGet(string route, out PageFactory factory) => _pages.TryGetValue(route, out factory!);

    public IReadOnlyCollection<string> Routes => _pages.Keys;

    /// <summary>
    /// The top tabs, in order: LB and RB move between them.
    /// Home is the first page itself; Games, Watch and Music are the spaces.
    /// </summary>
    public static readonly IReadOnlyList<string> Tabs = [Home, Games, Media, Music, Search, Settings];

    /// <summary>The Music tab is there (setting MusicTab, ShellAppearance): off, no way leads to it.</summary>
    public static bool MusicTab
    {
        get => _musicTab;
        set
        {
            if (_musicTab == value) return;
            _musicTab = value;
            TabsChanged?.Invoke();
        }
    }

    private static bool _musicTab;

    /// <summary>A tab came or went: the tab bars on screen or under a page name them again.</summary>
    public static event System.Action? TabsChanged;

    /// <summary>The name a placeholder shows for a route that has no page yet.</summary>
    public static string DisplayName(string route) => route.ToLowerInvariant() switch
    {
        Home => "Home",
        Games => "Games",
        GameGrid => "All games",
        GameDetails => "Game",
        Media => "Watch",
        Films => "Films",
        Shows => "Shows",
        Music => "Music",
        MusicSearch => "Search music",
        Search => "Search",
        Settings => "Settings",
        Setup => $"Set up {Couch.Core.Brand.AppName}",
        About => $"About {Couch.Core.Brand.AppName}",
        ApiKeys => global::Couch.Shell.Pages.Settings.ApiKeysPage.Title,
        Error => "Something went wrong",
        Stats => global::Couch.Shell.Pages.Stats.StatsPage.Title,
        Recap => "Your year",
        _ => route,
    };
}

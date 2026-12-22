using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Couch.Core.Logging;
using Couch.Media.Data;
using Couch.Platform.Windows;
using Couch.Shell.Host;
using Couch.Shell.Pages.Home;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Search;

/// <summary>
/// Registers the search page (route "search"). Games come from the shell's game library (the
/// one the home and games screens share); films and shows from %LOCALAPPDATA%\Maru\media.db
/// when it exists (read when the page opens, then closed).
/// </summary>
public static class SearchRoutes
{
    public static void Register(ShellRoutes routes) =>
        routes.Add(ShellRoutes.Search, (host, arg) => new SearchPage(Context(host), arg as string ?? ""));

    private static SearchContext Context(ShellHost host)
    {
        var games = HomeRoutes.For(host);
        return new SearchContext
        {
            // The games are already the profile in use's (GameLibraryState.View); films and shows follow its limits too.
            Items = () => SearchSources.Games(games.Library.Games).Concat(Media(host.Log, Couch.Shell.Pages.Profiles.ProfilesShell.For(host).Scope, Servers())),
            Index = () => Index(games.Library.Games, Couch.Shell.Pages.Profiles.ProfilesShell.For(host).Scope, host.Log),
            // A Plex title's picture comes from its server through the media side's loader (with
            // the token), every other from a file.
            LoadArt = (item, apply) =>
            {
                if (SearchSources.IsPlexArt(item.Picture))
                    Couch.Shell.Pages.Media.MediaShell.Current?.Artwork.Now(item.Picture, T.Floor.Found.FocusWidth, img => { if (img is not null) apply(img); });
                else games.Images.LoadInto(item.Picture, T.Floor.Found.FocusWidth, apply);
            },
            Open = item =>
            {
                host.Log.Line($"search: open {item.Kind} {item.Title} ({item.Id})");
                // A film or show opens its own details page; the Watch route ignores an id, so
                // going there showed the Watch home instead of the film that was chosen.
                if (SearchSources.MediaTargetFor(item) is { } target)
                    Couch.Shell.Pages.Media.MediaNavigation.Go(Couch.Shell.Pages.Media.MediaRoute.For(host), target);
                else
                    host.Navigate(item.Kind == SearchKind.Game ? ShellRoutes.GameDetails : ShellRoutes.Media, item.Id);
            },
            Log = host.Log,
            Back = () => host.Frame.GoBack(),
            // Kept beside the grid views (views.json, in this Windows user's data folder).
            Recent = ShellViews.Shared,
            // Before anything was ever searched: what was played last, a name each.
            Suggestions = () => [.. Couch.Shell.Pages.Games.GameQueries.ContinuePlaying(games.Library.Games).Take(5).Select(g => g.Name)],
        };
    }

    // The index Search opened with last, and what it was made from. Making it reads and groups
    // every film and folds every title (9.5 ms with 2,000 games and 500 films, each time Search
    // opened), so it is kept while all of these are the same: the games list (a new list each time
    // the library or the profile's view of it changes), the profile in use, and media.db
    // (MediaDatabase.ChangeStamp moves with every write, a scan's in another process included).
    // The Plex servers' lists count too (each server's lists are new objects after every read of it).
    private sealed record KeptIndex(IReadOnlyList<Couch.Library.Games.Game> Games, Couch.Core.Profiles.ProfileScope Scope,
        MediaDatabase Media, MediaChangeStamp Stamp, IReadOnlyList<object> Plex, SearchIndex Index);

    /// <summary>The Plex servers Watch holds (PlexInWatch), read so far; none when it is off or nobody is signed in.</summary>
    private static IReadOnlyList<Couch.Shell.Pages.Media.IMediaLibrary> Servers() =>
        Couch.Shell.Pages.Media.MediaShell.Current?.Remotes?.Invoke() ?? [];

    // What the Plex side of the index was made from: each server's film and show lists.
    private static IReadOnlyList<object> PlexLists(IReadOnlyList<Couch.Shell.Pages.Media.IMediaLibrary> servers) =>
        [.. servers.SelectMany(s => new object[] { s.Films(), s.Shows() })];

    private static KeptIndex? _kept;

    internal static SearchIndex Index(IReadOnlyList<Couch.Library.Games.Game> games, Couch.Core.Profiles.ProfileScope scope, ILogger log)
    {
        // Without the media side's own connection the films are read from the file each time (below): nothing kept.
        var servers = Servers();
        if (Couch.Shell.Pages.Media.MediaShell.Current?.Database is not { } media)
            return new SearchIndex(SearchSources.Games(games).Concat(Media(log, scope, servers)));
        MediaChangeStamp stamp;
        try { stamp = media.ChangeStamp(); }
        catch (Exception ex)
        {
            log.Warn($"search: could not read media.db's change stamp: {ex.Message}; the index is made again");
            return new SearchIndex(SearchSources.Games(games).Concat(Media(log, scope, servers)));
        }
        var plex = PlexLists(servers);
        if (_kept is { } kept && ReferenceEquals(kept.Games, games) && ReferenceEquals(kept.Scope, scope)
            && ReferenceEquals(kept.Media, media) && kept.Stamp == stamp
            && kept.Plex.Count == plex.Count && kept.Plex.Zip(plex).All(p => ReferenceEquals(p.First, p.Second)))
            return kept.Index;
        var index = new SearchIndex(SearchSources.Games(games).Concat(Media(log, scope, servers)));
        _kept = new KeptIndex(games, scope, media, stamp, plex, index);
        return index;
    }

    /// <summary>The media folders' films and shows, then the Plex servers' (each title once).</summary>
    private static IReadOnlyList<SearchItem> Media(ILogger log, Couch.Core.Profiles.ProfileScope scope, IReadOnlyList<Couch.Shell.Pages.Media.IMediaLibrary> servers)
    {
        var local = Local(log, scope);
        if (servers.Count == 0) return local;
        try
        {
            var plex = SearchSources.Plex(servers, local, scope.AllowsWatch).ToList();
            log.Line($"search: {plex.Count} films and shows from {servers.Count} Plex server(s)");
            return [.. local, .. plex];
        }
        catch (Exception ex)
        {
            log.Warn($"search: could not read the Plex servers' films and shows: {ex.Message}; searching without them");
            return local;
        }
    }

    private static IReadOnlyList<SearchItem> Local(ILogger log, Couch.Core.Profiles.ProfileScope scope)
    {
        // The media side's own connection when it is up: opening another one (and checking its
        // tables) on the interface thread every time Search opened held up the tab switch.
        if (Couch.Shell.Pages.Media.MediaShell.Current is { } media)
        {
            try { return [.. SearchSources.Media(media.Database, scope.AllowsWatch)]; }
            catch (Exception ex)
            {
                log.Warn($"search: could not read the films and shows: {ex.Message}; searching games only");
                return [];
            }
        }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return [];
        string path = MediaDatabase.DefaultPath(WindowsAppPaths.Create());
        if (!File.Exists(path)) return [];
        try
        {
            using var db = MediaDatabase.Open(path, log);
            return [.. SearchSources.Media(db, scope.AllowsWatch)];
        }
        catch (Exception ex)
        {
            log.Warn($"search: could not read {path}: {ex.Message}; searching games only");
            return [];
        }
    }
}

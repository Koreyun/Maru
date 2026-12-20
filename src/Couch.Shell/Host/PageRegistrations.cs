namespace Couch.Shell.Host;

/// <summary>
/// Every screen the shell knows, registered once at start-up. To add a screen, add one line:
/// <c>routes.Add(ShellRoutes.Media, (host, arg) => new MediaPage(host));</c>
/// or call your module's own Register method, as the games screens do.
/// </summary>
public static class PageRegistrations
{
    public static void AddAll(ShellRoutes routes)
    {
        global::Couch.Shell.Pages.Home.HomeRoutes.Register(routes); // home, games grid, game details
        global::Couch.Shell.Pages.Media.MediaRoute.Register(routes); // films and shows home, details, player
        global::Couch.Shell.Pages.Plex.PlexRoute.Register(routes); // Plex: sign-in by code, a server's films and shows
        global::Couch.Shell.Pages.Music.MusicRoute.Register(routes); // Music: what plays in Spotify, shelves, its search and sign-in
        global::Couch.Shell.Pages.Search.SearchRoutes.Register(routes); // search (keyboard, games, films, shows)
        global::Couch.Shell.Pages.Settings.SettingsRoutes.Register(routes); // settings, first-run setup, error screens
        global::Couch.Shell.Pages.Stats.StatsRoutes.Register(routes); // play stats and the yearly recap
    }
}

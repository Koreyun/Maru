using System;
using System.IO;
using System.Net.Http;
using Avalonia.Threading;
using Couch.Core.Audio;
using Couch.Core.Ipc;
using Couch.Media.Metadata;
using Couch.Media.Spotify;
using Couch.Platform.Windows;
using Couch.Platform.Windows.Audio;
using Couch.Shell.Host;
using Couch.Shell.Pages.Media;
using Couch.Shell.Pages.Settings;

namespace Couch.Shell.Pages.Music;

/// <summary>
/// Music in the shell: the tab, its search, an album's or a playlist's songs, and the sign-in. One
/// session for the shell, made the first time any of them opens; nothing is asked of Spotify before.
/// </summary>
public static class MusicRoute
{
    public const string SignInKey = "music/sign-in";

    /// <summary>The songs of one album or playlist (the argument is its SpotifyTile).</summary>
    public const string SongsKey = "music/songs";

    /// <summary>The sign-in page's title and Settings' row.</summary>
    public const string SignInName = "Spotify";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static MusicContext? _shared;

    /// <summary>Signed in: Y in Music searches Spotify; until then it is the shell's own Search.</summary>
    public static bool CanSearch => _shared is { Session.SignedIn: true };

    public static void Register(ShellRoutes routes)
    {
        routes.Add(ShellRoutes.Music, (host, _) => new MusicPage(For(host)));
        routes.Add(ShellRoutes.MusicSearch, (host, arg) => new MusicSearchPage(For(host), arg as string ?? ""));
        routes.Add(SignInKey, (host, _) => new MusicSignInPage(For(host).Session, ApiKeyAccess.Store(), SettingsRoutes.For(host)));
        routes.Add(SongsKey, (host, arg) => arg is SpotifyTile list ? new MusicSongsPage(For(host), list) : new MusicPage(For(host)));
    }

    private static MusicContext For(ShellHost host)
    {
        if (_shared is { } made) return made;
        string folder = Path.Combine(WindowsAppPaths.Create().DataDirectory, "spotify");
        var session = new MusicSession(new SpotifyClient(Http, ApiKeyAccess.Store(), host.Log), new WindowsSpotifyApp(host.Log), Environment.MachineName,
            a => Dispatcher.UIThread.Post(a), host.Log, Path.Combine(folder, "shelves.json"));
        // Behind a game or the desk nothing is asked of Spotify; back in front it is read again at once.
        host.Window.Deactivated += (_, _) => session.Away = true;
        host.Window.Activated += (_, _) => session.Away = false;
        // Music paused for a game is the person's own again once they press a button here (MusicPause).
        session.Pressed += () => Dispatcher.UIThread.Post(() => _ = host.SendToAgent(new MusicTaken(NowPlayingWords.App("Spotify.exe"))));
        return _shared = new MusicContext
        {
            Session = session,
            Artwork = new ArtworkLoader(host.Log, Http, 96L * 1024 * 1024, new TmdbArtworkCache(Path.Combine(folder, "artwork"), host.Log)),
            Navigate = host.Navigate,
        };
    }
}

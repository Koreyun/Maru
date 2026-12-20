namespace Couch.Core.Audio;

/// <summary>
/// What plays on the PC, as Windows' media sessions say (Spotify, a browser, a music player): for
/// the quick menu's Now playing (agent to shell, NowPlayingStatus). <paramref name="ArtFile"/> is a
/// copy of the session's picture the agent keeps on this PC, or null. Read only.
/// </summary>
public sealed record NowPlaying(string SessionId, string Title, string? Artist, string App, bool Playing, string? ArtFile, bool CanNext, bool CanPrevious = false);

/// <summary>The quick menu's music buttons (MediaControl.Action), left to right: previous, play or pause, next.</summary>
public static class MediaActions
{
    public const string Previous = "previous";
    public const string PlayPause = "play-pause";
    public const string Next = "next";

    public static bool Known(string action) => action is Previous or PlayPause or Next;
}

/// <summary>The words Now playing shows for a session (pure, so tested without Windows).</summary>
public static class NowPlayingWords
{
    /// <summary>
    /// The app's name from Windows' session id: "Spotify.exe" is Spotify, "Chrome" Chrome, a store
    /// app's "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic" its last part ("ZuneMusic").
    /// </summary>
    public static string App(string sessionId)
    {
        string s = sessionId.Trim();
        int bang = s.LastIndexOf('!');
        if (bang >= 0 && bang + 1 < s.Length) s = s[(bang + 1)..];
        int slash = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
        if (slash >= 0 && slash + 1 < s.Length) s = s[(slash + 1)..];
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        int dot = s.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < s.Length && !s.Contains(' ')) s = s[(dot + 1)..]; // Microsoft.ZuneMusic -> ZuneMusic
        if (s.Length == 0) return "Music";
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>The title to show: the session's own, else the app's name (a browser tab with no title).</summary>
    public static string Title(string? title, string app) => string.IsNullOrWhiteSpace(title) ? app : title.Trim();

    /// <summary>The artist line, or null when there is none (the panel then shows no line for it).</summary>
    public static string? Artist(string? artist) => string.IsNullOrWhiteSpace(artist) ? null : artist.Trim();
}

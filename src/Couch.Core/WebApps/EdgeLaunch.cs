using System.Text;

namespace Couch.Core.WebApps;

/// <summary>How Edge shows a web app (setting WebAppWindow).</summary>
public enum WebAppWindow
{
    /// <summary>
    /// An app window (--app) started full screen (--kiosk, or --start-fullscreen) with the app's own profile
    /// folder (--user-data-dir): no tabs or address bar, and the sign-in is kept. The default.
    /// </summary>
    App,

    /// <summary>
    /// Edge's kiosk mode, digital signage type (--kiosk URL --edge-kiosk-type=fullscreen):
    /// locked down further, but Microsoft runs it InPrivate, so the person signs in every time.
    /// </summary>
    Kiosk,
}

/// <summary>What Guide (or the quick menu chord) does to a web app when it brings Maru back (setting WebAppReturn).</summary>
public enum WebAppReturnMode
{
    /// <summary>The app's window is closed; its sign-in stays in its profile folder.</summary>
    Close,

    /// <summary>The app's window is minimised and keeps running; opening the tile again brings it back where it was.</summary>
    Minimise,
}

/// <summary>Everything that shapes one launch besides the app itself.</summary>
public sealed record EdgeLaunchOptions
{
    public WebAppWindow Window { get; init; } = WebAppWindow.App;

    /// <summary>Edge says it is a TV to apps that want it (setting WebAppTvUserAgent, a workaround).</summary>
    public bool TvUserAgent { get; init; } = true;

    /// <summary>
    /// Edge starts on an empty page and listens on the DevTools pipe its starter hands it (Core
    /// TvPage), which then opens the app's address.
    /// </summary>
    public bool TvPage { get; init; }

    /// <summary>
    /// The app window is opened with --kiosk instead of --start-fullscreen, so Edge leaves out its
    /// "To exit full screen, press and hold Esc" box (setting WebAppHideFullScreenBox, a workaround).
    /// </summary>
    public bool HideFullScreenBox { get; init; } = true;

    /// <summary>No sound from the page (--mute-audio). Only the desk tests set it.</summary>
    public bool Muted { get; init; }

    /// <summary>Where the window opens (the top-left corner of the screen the shell is on), so full screen fills that screen; null: Edge's choice.</summary>
    public (int X, int Y)? Position { get; init; }
}

/// <summary>
/// Microsoft Edge's command line for a web app, and how to tell its processes from any other
/// Edge on the PC. Flags (checked November 2026):
///   - Microsoft's kiosk documentation ("Configure Microsoft Edge kiosk mode", learn.microsoft.com,
///     Edge 87 and later): `--kiosk URL --edge-kiosk-type=fullscreen` and `--no-first-run`; both
///     kiosk types "are running a Microsoft Edge InPrivate session", which is why App is the default.
///   - Chromium's switches, which Edge shares: `--app=URL` (a window with no browser toolbars),
///     `--start-fullscreen`, `--user-data-dir=DIR` (the profile; a second start with the same folder
///     hands its URL to the running one), `--no-default-browser-check`, `--window-position=X,Y`,
///     `--mute-audio` and `--user-agent=`.
///   - `--kiosk --app=URL` together (seen with Edge 160, December 2026): the same full-screen app
///     window without Edge's "To exit full screen" box. Unlike `--kiosk URL` it is not InPrivate:
///     cookies and the site's own storage were still there after closing and opening it again.
/// </summary>
public static class EdgeLaunch
{
    /// <summary>
    /// What Edge says it is to an app that only shows its TV screens to TVs (YouTube's
    /// youtube.com/tv). A workaround (setting WebAppTvUserAgent). Edge ignores its own
    /// --user-agent on youtube.com, so it is said again over the DevTools pipe (<see cref="TvPage"/>).
    /// A 2025 Samsung TV, as Samsung writes it (developer.samsung.com, "User-Agent String Format"):
    /// YouTube tells old TVs that they are no longer fully supported, so this needs a newer year now and then.
    /// </summary>
    public const string TvUserAgent =
        "Mozilla/5.0 (SMART-TV; Linux; Tizen 9.0) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/8.0 Chrome/120.0.6099.5 TV Safari/537.36";

    public const string ProfileSwitch = "--user-data-dir=";

    /// <summary>The arguments, one per item, unquoted (<see cref="CommandLine"/> joins them for Windows).</summary>
    public static IReadOnlyList<string> Arguments(WebApp app, string profileFolder, EdgeLaunchOptions options)
    {
        string url = options.TvPage ? WebApps.TvPage.StartPage : app.Url;
        var args = new List<string>
        {
            ProfileSwitch + profileFolder,
            "--no-first-run",
            "--no-default-browser-check",
        };
        if (options.Window == WebAppWindow.Kiosk)
        {
            args.Add("--kiosk");
            args.Add(url);
            args.Add("--edge-kiosk-type=fullscreen");
        }
        else
        {
            if (options.HideFullScreenBox) args.Add("--kiosk");
            args.Add("--app=" + url);
            if (!options.HideFullScreenBox) args.Add("--start-fullscreen");
        }
        if (options.Position is { } at) args.Add($"--window-position={at.X},{at.Y}");
        if (app.WantsTvUserAgent && options.TvUserAgent) args.Add("--user-agent=" + TvUserAgent);
        if (options.Muted) args.Add("--mute-audio");
        return args;
    }

    /// <summary>The arguments as one Windows command line (each quoted when it holds a space or a quote, by CommandLineToArgvW's rules).</summary>
    public static string CommandLine(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(Quote));

    private static string Quote(string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => c is ' ' or '\t' or '"')) return arg;
        var sb = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') sb.Append('\\', slashes * 2 + 1);
            else sb.Append('\\', slashes);
            slashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', slashes * 2);
        return sb.Append('"').ToString();
    }

    /// <summary>
    /// Whether a process with this command line belongs to the app with this profile folder:
    /// Edge passes --user-data-dir to every process it starts (renderers, the GPU, utilities),
    /// so the whole app is found and nothing of the desk's own Edge is. The folder must match
    /// exactly (webapps\plex is not webapps\plex-2).
    /// </summary>
    public static bool IsProfileProcess(string? commandLine, string profileFolder)
    {
        if (string.IsNullOrEmpty(commandLine)) return false;
        string want = Trim(profileFolder);
        int at = 0;
        while ((at = commandLine.IndexOf(ProfileSwitch, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int start = at + ProfileSwitch.Length;
            bool quotedWhole = at > 0 && commandLine[at - 1] == '"'; // "--user-data-dir=C:\a b\c"
            at = start;
            string value;
            if (quotedWhole)
            {
                int end = commandLine.IndexOf('"', start);
                value = end < 0 ? commandLine[start..] : commandLine[start..end];
            }
            else if (start < commandLine.Length && commandLine[start] == '"')
            {
                int end = commandLine.IndexOf('"', start + 1);
                value = end < 0 ? commandLine[(start + 1)..] : commandLine[(start + 1)..end];
            }
            else
            {
                int end = commandLine.IndexOfAny([' ', '\t', '"'], start);
                value = end < 0 ? commandLine[start..] : commandLine[start..end];
            }
            if (string.Equals(Trim(value), want, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string Trim(string path) => path.Trim().Replace('/', '\\').TrimEnd('\\');

    /// <summary>
    /// Where Edge may be, in order: the EdgePath setting when set, then the usual places for all
    /// users (Program Files (x86), Program Files) and for one user (%LOCALAPPDATA%).
    /// </summary>
    public static IReadOnlyList<string> Candidates(string? setting, string? programFilesX86, string? programFiles, string? localAppData)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(setting)) list.Add(Environment.ExpandEnvironmentVariables(setting.Trim()));
        const string tail = @"Microsoft\Edge\Application\msedge.exe";
        foreach (var root in new[] { programFilesX86, programFiles, localAppData })
            if (!string.IsNullOrWhiteSpace(root)) list.Add(Path.Combine(root, tail));
        return list;
    }

    /// <summary>The first of <see cref="Candidates"/> that exists, or null.</summary>
    public static string? Find(string? setting, Func<string, bool> exists, string? programFilesX86, string? programFiles, string? localAppData) =>
        Candidates(setting, programFilesX86, programFiles, localAppData).FirstOrDefault(exists);
}

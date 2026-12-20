namespace Couch.Core.Support;

/// <summary>
/// The video player (libmpv) is not shipped with Maru by default. When it is missing, the error
/// screen offers one action, "Install video player", which opens the install page: the person
/// chooses Install and Maru downloads the one pinned build and checks it
/// (Couch.Core.Install.VideoPlayerInstaller); it never happens on its own. If that cannot work
/// (no internet), the page shows these steps for doing it by hand at the PC, in plain words (no
/// build names, no folders to make: the tray's "Open the video player folder" makes and opens it).
/// Plain words first: everything outside the by-hand steps says "a free video player"; the
/// technical names (mpv.io, libmpv) appear only in those steps, where the person needs them to
/// find the right download (release candidate check, 5).
/// </summary>
public static class VideoPlayerGuide
{
    /// <summary>The error screen's one action.</summary>
    public const string ActionLabel = "Install video player";

    /// <summary>The tray menu item that makes and opens <see cref="Folder"/>.</summary>
    public const string TrayItem = "Open the video player folder";

    public const string Title = "Install the video player";

    /// <summary>What the install page says before anything starts.</summary>
    public static readonly string Text = "Films and shows play with a free video player. It is a download of about 30 MB, once.";

    /// <summary>The install button.</summary>
    public const string InstallLabel = "Install";

    /// <summary>After a failed install: the same thing by hand.</summary>
    public const string ByHandTitle = "Or install it by hand at the PC";

    /// <summary>The only words on screen that name the player's technical parts (see the class notes).</summary>
    public static readonly IReadOnlyList<string> Steps =
    [
        "At the PC, get the video player from its website: open mpv.io, go to Installation and download libmpv for 64-bit Windows.",
        $"From {Brand.AppName}'s icon by the clock, choose {TrayItem}.",
        "Unpack the download (Windows 10 needs the free 7-Zip for it) and copy the file named libmpv-2 into that folder, then play the film again here.",
    ];

    /// <summary>The folder's name inside the data folder.</summary>
    public const string FolderName = "mpv";

    /// <summary>Where the video player is looked for first: %LOCALAPPDATA%\Maru\mpv.</summary>
    public static string Folder(string localAppData) => Path.Combine(localAppData, Brand.DataFolder, FolderName);
}

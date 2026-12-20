namespace Couch.Core.Support;

/// <summary>The problems the shell explains on a full error screen.</summary>
public enum CouchErrorKind
{
    AgentNotRunning,
    TvNotSetUp,
    FrontendMissing,
    LibMpvMissing,
    LibraryScanFailed,
    /// <summary>library.db could not be opened or read (a newer version's file, a locked or damaged file).</summary>
    LibraryUnreadable,
    /// <summary>A game was asked to start and nothing started (the store refused, the launch threw).</summary>
    GameLaunchFailed,
    /// <summary>A game's program file is not where it was installed (moved, uninstalled, a drive not connected).</summary>
    GameMissing,
    /// <summary>A game asks for administrator rights, and Windows' prompt for them was cancelled.</summary>
    GameNeedsAdmin,
}

/// <summary>What the next button on an error screen does.</summary>
public enum CouchErrorAction
{
    /// <summary>Try the same thing again.</summary>
    TryAgain,
    /// <summary>Open the first-run setup.</summary>
    OpenSetup,
    /// <summary>Open the settings screen.</summary>
    OpenSettings,
    /// <summary>Show how to install the video player (VideoPlayerGuide).</summary>
    InstallVideoPlayer,
}

/// <summary>
/// One error screen: what happened (one sentence, no jargon), what to do (short steps), and
/// the one action that helps most. Every error screen also offers "Send logs" and Back.
/// </summary>
public sealed record CouchError(
    CouchErrorKind Kind,
    string Title,
    string WhatHappened,
    IReadOnlyList<string> WhatToDo,
    CouchErrorAction Action,
    string ActionLabel,
    string Detail = "");

/// <summary>The words for every error screen, in one place so they read the same everywhere.</summary>
public static class CouchErrors
{
    public static IReadOnlyList<CouchErrorKind> All { get; } = Enum.GetValues<CouchErrorKind>();

    /// <summary>The error screen for a problem; detail (a file name, a reason) is shown in small type.</summary>
    public static CouchError Describe(CouchErrorKind kind, string detail = "") => kind switch
    {
        CouchErrorKind.AgentNotRunning => new(kind,
            $"{Couch.Core.Brand.AppName} is not running in the background",
            $"The part of {Couch.Core.Brand.AppName} that switches the screens, sound and TV did not answer.",
            [
                $"On the PC, start {Couch.Core.Brand.AppName} from the Start menu. Its icon appears by the clock.",
                $"If the icon is already there, right-click it, choose {Couch.Core.Session.TrayText.Quit} and start {Couch.Core.Brand.AppName} again.",
            ],
            CouchErrorAction.TryAgain, "Try again", detail),

        CouchErrorKind.TvNotSetUp => new(kind,
            "The TV is not set up yet",
            $"{Couch.Core.Brand.AppName} does not know how to reach the TV, so it cannot wake it or switch it to this PC.",
            [
                // Both TVs setup pairs: an LG asks to Accept, not about USB debugging (overnight sweep, 2026-12-14).
                "Open setup, enter the TV's address, then allow it on the TV: “Allow USB debugging?” on Android TV, Accept on LG.",
                "Or switch TV control off in Settings and change the TV's input yourself.",
            ],
            CouchErrorAction.OpenSetup, "Open setup", detail),

        CouchErrorKind.FrontendMissing => new(kind,
            "The game library could not be opened",
            $"{Couch.Core.Brand.AppName}'s TV program is not where {Couch.Core.Brand.AppName} looks for it.",
            [
                $"Install {Couch.Core.Brand.AppName} again.",
            ],
            CouchErrorAction.OpenSettings, "Open settings", detail),

        CouchErrorKind.LibMpvMissing => new(kind,
            "Films and shows cannot play yet",
            "They play with a free video player that is not on this PC yet.",
            [$"Choose {VideoPlayerGuide.ActionLabel}. It downloads once, in a minute or two."],

            CouchErrorAction.InstallVideoPlayer, VideoPlayerGuide.ActionLabel, detail),

        CouchErrorKind.LibraryScanFailed => new(kind,
            "Your games could not be read",
            "Something went wrong part of the way through reading your installed games.",
            [
                "Try again. Games that were already found are still there.",
                "If it keeps happening, send the logs so the problem can be found.",
            ],
            CouchErrorAction.TryAgain, "Try again", detail),

        CouchErrorKind.LibraryUnreadable => new(kind,
            "Your saved library could not be opened",
            "Favourites and play time are missing until it opens.",
            [
                "Try again. Until it opens, your games are read fresh from your stores.",
                "If it keeps happening, send the logs so the problem can be found.",
            ],
            CouchErrorAction.TryAgain, "Try again", detail),

        CouchErrorKind.GameLaunchFailed => new(kind,
            "The game did not start",
            "Its store was asked to start it, and it did not open.",
            [
                "Try again. A store sometimes needs a moment after an update.",
                "If it still does not start, start it once on the PC from its store.",
            ],
            CouchErrorAction.TryAgain, "Try again", detail),

        CouchErrorKind.GameMissing => new(kind,
            "The game's files are not there",
            "The game is not where it was installed. It may have been moved or uninstalled, or its drive is not connected.",
            [
                "Connect the drive it was on, or install it again.",
                "Then refresh the library, so the list matches what is on the PC.",
            ],
            CouchErrorAction.TryAgain, "Refresh library", detail),

        CouchErrorKind.GameNeedsAdmin => new(kind,
            "The game asks for administrator rights",
            "Windows asked whether it may run as administrator, and it was not answered Yes.",
            [
                "At the PC: the game's program, Properties, Compatibility, clear “Run this program as an administrator”.",
                "Or start it at the PC and choose Yes.",
            ],
            CouchErrorAction.TryAgain, "Try again", detail),

        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}

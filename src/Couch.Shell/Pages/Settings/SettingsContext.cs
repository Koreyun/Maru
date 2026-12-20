using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Couch.Core.Support;
using Serilog;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// What the settings, setup and error pages need from the shell, so they can also be built
/// without a shell host (screenshots, tests).
/// </summary>
public sealed class SettingsContext
{
    public required ISettingsStore Store { get; init; }

    /// <summary>Opens a page on top.</summary>
    public Action<Control> Push { get; init; } = _ => { };

    /// <summary>Back one page (without offering Back to the page first).</summary>
    public Func<bool> Pop { get; init; } = () => false;

    /// <summary>The shell's own toast, for a message while another page is on top. Null: the page's own.</summary>
    public Action<string, Couch.Shell.Design.Controls.ToastKind>? Toast { get; init; }

    /// <summary>Opens the first-run setup.</summary>
    public Action OpenSetup { get; init; } = () => { };

    /// <summary>
    /// Leaves setup (Back on its first step, Close after saving). Null: back one page. In the
    /// setup window on the desk (Maru.exe --setup) it closes the window.
    /// </summary>
    public Action? LeaveSetup { get; init; }

    /// <summary>
    /// Setup was saved: writes the setup-done mark (Couch.Core.Setup.FirstRun.MarkDone) and
    /// returns a line for the log. Null where nothing is written for real (screenshots, tests).
    /// </summary>
    public Func<string>? MarkSetupDone { get; init; }

    /// <summary>
    /// Start with Windows for the installed Maru. Null leaves the switch out: Maru is not installed
    /// (a build folder), or nothing may be changed here (tests).
    /// </summary>
    public Couch.Core.Install.Autostart? Autostart { get; init; }

    /// <summary>Opens the settings screen.</summary>
    public Action OpenSettings { get; init; } = () => { };

    /// <summary>Opens the About screen.</summary>
    public Action OpenAbout { get; init; } = () => { };

    /// <summary>Opens "Online artwork and details" (the API keys).</summary>
    public Action OpenApiKeys { get; init; } = () => { };

    /// <summary>Opens Settings › Plex, the sign-in by code (null: no button, as in setup's window).</summary>
    public Action? OpenPlex { get; init; }

    /// <summary>Opens Settings › Spotify, its sign-in (null: no button, as in setup's window).</summary>
    public Action? OpenSpotify { get; init; }

    /// <summary>Opens Play stats (null: no button, as in setup's window).</summary>
    public Action? OpenStats { get; init; }

    /// <summary>Gathers the logs into a zip on the Desktop; returns what to tell the user.</summary>
    public Func<Task<(bool Ok, string Message)>> SendLogs { get; init; } =
        () => Task.FromResult((false, "Sending logs is not available here."));

    /// <summary>Starts surround's voice for the Speaker sync page (null: it cannot play here, as in tests and screenshots).</summary>
    public Func<Couch.Core.Audio.Surround.ISurroundSessions?> Surround { get; init; } = () => null;

    /// <summary>Read-only facts about this PC for setup (screens, sound devices, controller).</summary>
    public Func<Setup.ISetupProbe> Probe { get; init; } = () => new Setup.EmptySetupProbe();

    /// <summary>Saves the TV's address (tv-address.txt) when setup ends; returns the address saved.</summary>
    public Func<string, string> SaveTvAddress { get; init; } = a => a;

    /// <summary>
    /// Pairs with an LG TV at an address (the TV shows its Accept prompt) and saves the pairing;
    /// the Action hears progress. Null where nothing may reach the TV (screenshots, tests).
    /// </summary>
    public Func<string, Action<string>, Task<Couch.Tv.WebOs.WebOsPairResult>>? PairLgTv { get; init; }

    /// <summary>
    /// Downloads Google's Platform-Tools (adb.exe) when the person chooses it in setup. Null where
    /// nothing may be downloaded (a simulated PC, screenshots, tests).
    /// </summary>
    public Func<Couch.Core.Setup.IAdbDownloader?> AdbDownloader { get; init; } = () => null;

    /// <summary>The TV command a wake would send with these settings (AndroidTvCommands.WakeAndShowPc).</summary>
    public Func<Couch.Core.Settings.CouchSettings, string> TvWakeCommand { get; init; } = _ => "";

    /// <summary>
    /// Runs an update step through maru-agent (AgentUpdates.Run). The default answers "off", for
    /// screenshots and tests.
    /// </summary>
    public Func<Couch.Core.Install.UpdateStep, Task<Couch.Core.Install.UpdateReport>> Updates { get; init; } =
        _ => Task.FromResult(new Couch.Core.Install.UpdateReport(Couch.Core.Install.UpdateState.Off, "", null, "Updates are off: no update source is set."));

    /// <summary>
    /// The video player's installer ("Install video player"), or null where it cannot run
    /// (screenshots, tests without one): the install page then shows the steps by hand.
    /// </summary>
    public Func<Couch.Core.Install.IVideoPlayerInstaller?> VideoPlayerInstaller { get; init; } = () => null;

    /// <summary>Closes the shell once an update is being applied (the updater restarts Couch).</summary>

    public Action CloseForUpdate { get; init; } = () => { };

    public ILogger Log { get; init; } = Serilog.Core.Logger.None;

    /// <summary>The phone remote's paired phones, pairing codes and its one Windows step; offline by default.</summary>
    public IPhoneRemote PhoneRemote { get; init; } = PhoneRemoteService.Offline;

    /// <summary>
    /// Asks before something is undone (removing a media folder): title, one line, the action's
    /// word; Cancel is first and focused. Does nothing where there is no frame (screenshots).
    /// </summary>
    public Action<string, string, string, Action> Confirm { get; init; } = (_, _, _, _) => { };

    /// <summary>Rendering offscreen for screenshots: no timers, nothing saved for real.</summary>
    public bool Capture { get; init; }

    /// <summary>The error page for a problem, with its action wired to this context.</summary>
    public Control ErrorPage(CouchErrorKind kind, string detail = "", Action? tryAgain = null) =>
        new Errors.ErrorPage(this, CouchErrors.Describe(kind, detail), tryAgain);
}

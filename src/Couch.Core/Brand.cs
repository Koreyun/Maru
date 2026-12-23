namespace Couch.Core;

/// <summary>
/// The product's name and every name derived from it, in one place. The product is called
/// Maru (마루: the wooden-floored central hall of a Korean hanok, where the family gathers);
/// it was called Couch, and the code's namespaces and projects (Couch.*) keep that name.
/// Anything a person sees, and every file, process, pipe and folder name, comes from here.
/// </summary>
public static class Brand
{
    /// <summary>The name people see: window titles, the tray, the Start menu, the installer.</summary>
    public const string AppName = "Maru";

    /// <summary>The public project page: its releases, and where problems are reported.</summary>
    public const string ProjectPage = "https://github.com/Koreyun/Maru";

    /// <summary>The name in Hangul, shown small beside the wordmark (loading screen, About).</summary>
    public const string AppNameHangul = "마루";

    /// <summary>The name the product had before; data and settings made under it are carried over.</summary>
    public const string FormerName = "Couch";

    /// <summary>The shell's program, Maru.exe (its process name is <see cref="ShellProcess"/>).</summary>
    public const string ShellExe = ShellProcess + ".exe";
    public const string ShellProcess = "Maru";

    /// <summary>The background program with the tray icon, maru-agent.exe.</summary>
    public const string AgentExe = AgentProcess + ".exe";
    public const string AgentProcess = "maru-agent";

    /// <summary>
    /// The data folder's name under %LOCALAPPDATA% (settings, logs, the library). Velopack
    /// empties its install folder on uninstall, so this must never be the same as <see cref="PackId"/>.
    /// </summary>
    public const string DataFolder = "Maru";

    /// <summary>Couch's data folder, copied once into <see cref="DataFolder"/> (DataFolderMigration) and then left alone.</summary>
    public const string FormerDataFolder = "Couch";

    /// <summary>The Velopack pack id: the install folder %LOCALAPPDATA%\MaruApp. Never "Maru" (see DataFolder).</summary>
    public const string PackId = "MaruApp";

    /// <summary>
    /// The start-with-Windows value under HKCU\...\Run. Couch's value, <see cref="FormerAutostartValue"/>,
    /// is taken over (removed) when start with Windows is switched on or off.
    /// </summary>
    public const string AutostartValue = "Maru";
    public const string FormerAutostartValue = "Couch";

    /// <summary>Per-user names of the agent's pipe, the tray's and session's mutexes and the curtain's signal.</summary>
    public const string PipePrefix = "Maru.Agent.";
    public const string TrayMutex = @"Local\Maru.Tray";
    public const string SessionMutex = @"Local\Maru.Session";
    public const string CurtainSignal = @"Local\Maru.Curtain";

    /// <summary>
    /// Set by `maru-agent update apply` just before Velopack's updater starts: the tray quits
    /// cleanly at the desk (its icon put away), so the updater finds nothing of Maru to kill.
    /// </summary>
    public const string TrayQuitForUpdateSignal = @"Local\Maru.Tray.QuitForUpdate";

    /// <summary>The links that switch between the TV and the desk (maru://start, MaruLink), and the running tray's signals for them.</summary>
    public const string LinkScheme = "maru";
    public const string LinkSignal = @"Local\Maru.Tray.Link";

    /// <summary>
    /// One full-screen shell at a time (Maru.exe, ShellInstance): its mutex, and the signal a second
    /// start sets to bring the running one to the front.
    /// </summary>
    public const string ShellMutex = @"Local\Maru.Shell";
    public const string ShellShowSignal = @"Local\Maru.Shell.Show";

    /// <summary>Set by the agent once the screens are switched to the TV: a shell started held (ShellStartsDuringSwitch) may open its window.</summary>
    public const string ShellScreensReadySignal = @"Local\Maru.Shell.ScreensReady";

    /// <summary>
    /// The desk's settings window (Maru.exe --settings-window): one at a time. The tray sets the
    /// first signal to bring an open window to the front, the second to bring it to the front on
    /// Updates and check; a window that finds them already made hands over and closes.
    /// </summary>
    public const string SettingsWindowSignal = @"Local\Maru.SettingsWindow";
    public const string SettingsWindowUpdatesSignal = @"Local\Maru.SettingsWindow.Updates";

    /// <summary>Couch's tray mutex: while an older Couch tray runs, a Maru tray does not start (two would both switch).</summary>
    public const string FormerTrayMutex = @"Local\CouchTray";

    /// <summary>The quick menu window's title: mouse mode tells it from the shell's main window by it (only the shell turns mouse mode off).</summary>
    public const string QuickMenuTitle = AppName + " quick menu";

    /// <summary>The daily log file's prefix: maru-20261115.log.</summary>
    public const string LogPrefix = "maru-";
}

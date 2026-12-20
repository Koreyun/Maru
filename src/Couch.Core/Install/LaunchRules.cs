namespace Couch.Core.Install;

/// <summary>What maru-agent does when it is started with no command.</summary>
public enum NoCommandAction
{
    /// <summary>Print the help and stop (a build folder, a terminal).</summary>
    Help,
    /// <summary>Start the tray, live, with no console window (an installed copy: the Start menu shortcut).</summary>
    Tray,
}

/// <summary>
/// Velopack's Start menu shortcut starts the main exe with no arguments and cannot add any
/// (vpk pack has no option for it). So an installed maru-agent started bare starts the tray,
/// the same way start-with-Windows does ("tray --live" in a hidden console); a copy run from a
/// build folder keeps printing its help, so nothing acts unless someone asks for it.
/// </summary>
public static class LaunchRules
{
    /// <summary>The arguments the tray is started with: the same as start with Windows.</summary>
    public static readonly IReadOnlyList<string> TrayArguments = ["tray", "--live"];

    public static NoCommandAction NoCommand(bool installed) => installed ? NoCommandAction.Tray : NoCommandAction.Help;
}

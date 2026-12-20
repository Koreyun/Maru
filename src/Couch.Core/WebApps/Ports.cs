namespace Couch.Core.WebApps;

/// <summary>One Edge process of a web app: its id, and whether it has a window on screen (minimised counts).</summary>
public sealed record AppProcess(int Pid, bool HasWindow);

/// <summary>
/// What a web app's run needs from Windows: Edge, the app's processes (those with its profile
/// folder on their command line, never the desk's own Edge) and its windows. Couch.Library's
/// WindowsWebAppHost is the real one; tests fake it. Each call that changes something returns
/// how many windows or processes it touched, for the log.
/// </summary>
public interface IWebAppHost
{
    /// <summary>msedge.exe (the EdgePath setting first, then its usual places), or null when Edge is not on this PC.</summary>
    string? FindEdge(string? setting);

    /// <summary>Makes the app's profile folder if it is not there.</summary>
    void EnsureFolder(string folder);

    /// <summary>The app's Edge processes now.</summary>
    IReadOnlyList<AppProcess> Processes(string profileFolder);

    /// <summary>Starts Edge with this command line; its process id.</summary>
    int Start(string edge, string arguments);

    /// <summary>
    /// Starts Edge with this command line and opens the page as a TV (<see cref="TvPage"/>); its
    /// process id. Throws when the page could not be opened, with that Edge ended again.
    /// <paramref name="note"/> takes lines for the log, also after the return.
    /// </summary>
    int StartTv(string edge, string arguments, TvPage page, Action<string> note);

    /// <summary>Restores the app's windows (minimised by an earlier Guide) and asks for the front.</summary>
    int Restore(string profileFolder);

    /// <summary>Asks the app's windows to close, as their X would.</summary>
    int Close(string profileFolder);

    /// <summary>Minimises the app's windows.</summary>
    int Minimise(string profileFolder);

    /// <summary>Ends the app's processes (after a close that did not finish).</summary>
    int End(string profileFolder);
}

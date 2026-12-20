namespace Couch.Core.Install;

/// <summary>
/// Where an installed Maru program keeps its working folder. Velopack starts maru-agent (hooks,
/// relaunch) and the Start menu's conhost with the working folder in current\, and every
/// program started from there without a folder of its own inherits it: on 2026-11-17 the adb
/// server started for "tv: home screen" kept current\ open for good, so Velopack could not move
/// current\ aside and the update failed ("being used by another process") until a reboot. An
/// installed copy therefore moves to Windows' system folder first thing (what programs started
/// at sign-in get). A build folder is left alone, so relative paths on a command line still work.
/// </summary>
public static class WorkingFolder
{
    /// <summary>
    /// The folder to move to, or null to stay. <paramref name="exeFolder"/> is the program's own
    /// folder; it counts as installed when Velopack's Update.exe sits in the folder above.
    /// </summary>
    public static string? MoveTo(string working, string exeFolder, string systemFolder, Func<string, bool> fileExists)
    {
        string exe = Trim(exeFolder);
        string? root = Path.GetDirectoryName(exe);
        if (root is null || !fileExists(Path.Combine(root, "Update.exe"))) return null;
        return IsInside(Trim(working), exe) ? systemFolder : null;
    }

    private static bool IsInside(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);

    private static string Trim(string p) => p.Replace('/', '\\').TrimEnd('\\');
}

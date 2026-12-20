using Couch.Core.IO;

namespace Couch.Core.Install;

/// <summary>What the uninstaller decided about the data folder: delete it or keep it, and why (for the log).</summary>
public sealed record DataRemovalPlan(bool Remove, string Folder, string Reason);

/// <summary>Decisions the uninstaller makes, kept free of Windows calls so they can be tested.</summary>
public static class UninstallRules
{
    /// <summary>
    /// Whether the HKCU Run value "Couch" (start with Windows) belongs to the copy being
    /// uninstalled. It does when the command names an exe inside the install folder; a value
    /// that points somewhere else (a build from the source tree, another copy) is left alone.
    /// </summary>
    public static bool AutostartBelongsToInstall(string? runCommand, string installRoot)
    {
        if (string.IsNullOrWhiteSpace(runCommand) || string.IsNullOrWhiteSpace(installRoot)) return false;
        string root = installRoot.Replace('/', '\\').TrimEnd('\\') + @"\";
        string command = runCommand.Replace('/', '\\');
        return command.Contains(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the uninstaller deletes the data folder (setting RemoveDataOnUninstall, off by
    /// default). Only when the setting is on, and only when <paramref name="dataDirectory"/> is
    /// exactly &lt;data root&gt;\Maru (the data root is %LOCALAPPDATA%, or MARU_DATA_ROOT in a test):
    /// never the install folder (MaruApp), Couch's old folder, the prototype's CouchMode, a
    /// folder that overlaps the install, or anything else.
    /// </summary>
    public static DataRemovalPlan PlanDataRemoval(bool removeDataOnUninstall, string dataDirectory, string dataRoot, string installRoot)
    {
        string folder = dataDirectory ?? "";
        if (!removeDataOnUninstall)
            return new(false, folder, $"RemoveDataOnUninstall is off: settings, logs and library in {folder} are kept");
        if (!IsFullPath(folder) || !IsFullPath(dataRoot))
            return new(false, folder, $"RemoveDataOnUninstall is on, but the data folder '{folder}' is not a full path; kept");
        string expected = Norm(dataRoot) + Brand.DataFolder + "\\";
        if (!Norm(folder).Equals(expected, StringComparison.OrdinalIgnoreCase))
            return new(false, folder, $"RemoveDataOnUninstall is on, but {folder} is not the data folder {expected.TrimEnd('\\')}; kept");
        if (string.IsNullOrWhiteSpace(installRoot) || UpdateRules.Overlaps(folder, installRoot))
            return new(false, folder, $"RemoveDataOnUninstall is on, but {folder} overlaps the install folder '{installRoot}'; kept");
        return new(true, folder, $"RemoveDataOnUninstall is on: deleting {folder} (settings, logs, library, artwork, the TV key)");
    }

    /// <summary>
    /// Carries out the plan: deletes the folder if the plan says so and it is there. Returns the
    /// lines for the log (written to %TEMP% by the caller, since the data folder's own logs go too).
    /// Never throws for a folder that cannot be deleted (a file still open): it says so and leaves the rest.
    /// </summary>
    public static IReadOnlyList<string> RemoveData(IFolderFileSystem fs, DataRemovalPlan plan)
    {
        var lines = new List<string> { "uninstall: " + plan.Reason };
        if (!plan.Remove) return lines;
        if (!fs.DirectoryExists(plan.Folder))
        {
            lines.Add($"uninstall: {plan.Folder} is not there; nothing to delete");
            return lines;
        }
        int files = fs.EnumerateFiles(plan.Folder).Count();
        try
        {
            fs.DeleteDirectory(plan.Folder);
            lines.Add($"uninstall: deleted {plan.Folder} ({files} files); now: {(fs.DirectoryExists(plan.Folder) ? "still there" : "gone")}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lines.Add($"uninstall: could not delete all of {plan.Folder}: {ex.Message}; what is left stays (delete it by hand)");
        }
        return lines;
    }

    /// <summary>A drive-rooted Windows path (C:\...) with no "." or ".." parts.</summary>
    private static bool IsFullPath(string p)
    {
        if (string.IsNullOrWhiteSpace(p)) return false;
        string n = p.Replace('/', '\\');
        if (n.Length < 3 || !char.IsAsciiLetter(n[0]) || n[1] != ':' || n[2] != '\\') return false;
        return !n.Split('\\').Any(part => part is "." or "..");
    }

    private static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\') + "\\";
}

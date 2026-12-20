using Couch.Core.IO;

namespace Couch.Platform.Windows;

/// <summary>Maru's folders under the signed-in user's %LOCALAPPDATA%.</summary>
public static class WindowsAppPaths
{
    /// <summary>
    /// For isolated tests only (such as the update proof in docs/PACKAGING.md): a folder used in
    /// place of %LOCALAPPDATA%, so a test copy reads and writes Maru\ (and Couch\ for the
    /// migration) and looks for CouchMode\ there and never in the real data folder. Unset (the
    /// normal case) means %LOCALAPPDATA%. COUCH_DATA_ROOT, the name before the rename, still works.
    /// </summary>
    public const string DataRootVariable = DataRoot.Variable;

    /// <summary>The folder that stands for %LOCALAPPDATA%.</summary>
    public static string LocalRoot() =>
        DataRoot.Resolve(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static IAppPaths Create() => new AppPaths(LocalRoot());

    /// <summary>
    /// The first thing the agent and the shell do: carry Couch's data folder over to Maru's if
    /// that has not happened yet (DataFolderMigration: copies only, Couch's folder is left as it
    /// is), then the paths. The lines are for the log, which opens in the new folder afterwards.
    /// </summary>
    public static IAppPaths CreateAndMigrate(out IReadOnlyList<string> migrationLines)
    {
        string root = LocalRoot();
        var fs = new PhysicalFolderFileSystem();
        var run = DataFolderMigration.Run(fs, root, Environment.ProcessId);
        // Then, once: fill in anything an earlier, partial copy missed (never overwriting).
        migrationLines = [.. run.Lines, .. DataFolderMigration.Repair(fs, root).Lines];
        return new AppPaths(root);
    }
}

namespace Couch.Core.IO;

/// <summary>Where Maru keeps its files. The platform layer decides the base folder.</summary>
public interface IAppPaths
{
    /// <summary>%LOCALAPPDATA%\Maru</summary>
    string DataDirectory { get; }

    /// <summary>%LOCALAPPDATA%\Maru\settings.json</summary>
    string SettingsFile { get; }

    /// <summary>%LOCALAPPDATA%\Maru\logs</summary>
    string LogDirectory { get; }
}

/// <summary>Maru's folder layout under a given local-app-data folder (Couch's old folder: DataFolderMigration).</summary>
public sealed class AppPaths : IAppPaths
{
    public AppPaths(string localAppData)
    {
        DataDirectory = Path.Combine(localAppData, Brand.DataFolder);
        SettingsFile = Path.Combine(DataDirectory, "settings.json");
        LogDirectory = Path.Combine(DataDirectory, "logs");
    }

    public string DataDirectory { get; }
    public string SettingsFile { get; }
    public string LogDirectory { get; }
}

namespace Couch.Core.Settings;

// Package 6 (ship it): what the uninstaller does with the person's data.
public sealed partial class CouchSettings
{
    /// <summary>
    /// When Maru is uninstalled, also delete its data folder (%LOCALAPPDATA%\Maru: settings, the
    /// library, artwork, logs, the TV's key). Off: the folder is kept, so a reinstall picks up
    /// where it left off. The uninstall hook deletes only that exact folder (UninstallRules.PlanDataRemoval),
    /// never the install folder or the prototype's, and logs to %TEMP% first.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, $"Delete my library and settings when {Brand.AppName} is uninstalled", $"When {Brand.AppName} is uninstalled, also delete its settings, library, pictures and logs. Off: they are kept for a reinstall.", Tier = SettingTier.More)]
    public bool RemoveDataOnUninstall { get; init; }
}

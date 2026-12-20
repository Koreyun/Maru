namespace Couch.Core.Settings;

// Network shares (SMB, and NFS through Windows' NFS client,
// which shows an export as \\server\export) as media folders. The shares themselves are
// MediaFolders entries (\\server\share\folder), added in the desk's settings window with their
// credentials in Windows' Credential Manager (Core Shares). These are the named settings around them.
public sealed partial class CouchSettings
{
    /// <summary>
    /// How long a share may take to say whether a folder is there before it counts as not
    /// connected (Core ShareProbe). A share that is asleep can take 20 s or more.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Wait for a network share", "How long a share may take to answer before it counts as not connected. Its films stay in the library meanwhile.", Min = 2, Max = 60, Unit = "s", Tier = SettingTier.More)]
    public int ShareTimeoutSeconds { get; init; } = 10;

    /// <summary>A share's folders that take longer than this to list are left as they were, as if it
    /// were not connected.</summary>
    [SettingInfo(SettingGroup.Watching, "Longest look through a share", "A network share that takes longer than this to list is left as it was and looked at again later.", Min = 1, Max = 60, Unit = "min", Tier = SettingTier.More)]
    public int ShareScanTimeoutMinutes { get; init; } = 10;

    /// <summary>
    /// Workaround: Windows' change notifications over SMB are unreliable (they stop after a
    /// network blip, and some NAS boxes never send them), so a share is looked at on a timer
    /// (every ShareLookMinutes) instead of being watched. Off: watched like a local folder.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Look at shares on a timer", "Workaround: changes on network shares are often never reported, so shares are looked at every few minutes instead.", Workaround = true, RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool WatchSharesByTimer { get; init; } = true;

    /// <summary>How often the films on network shares are looked at when shares are on a timer.</summary>
    [SettingInfo(SettingGroup.Watching, "Look at shares every", "How often films added to a network share are looked for.", Min = 5, Max = 120, Step = 5, Unit = "min", RequiresRestart = true, Tier = SettingTier.More)]
    public int ShareLookMinutes { get; init; } = 15;
}

namespace Couch.Core.Settings;

// Maru's own caches within a budget, so it never fills the disk by itself (Core IO/FolderBudget).
// The others already have theirs: previews, trickplay strips, TMDB pictures
// (300 MB), the TV's captures and Now playing's pictures.
public sealed partial class CouchSettings
{
    /// <summary>
    /// The most disk space the frosted backdrops may take (cache\blur: one per picture and size,
    /// made once so a focus move never blurs again). Over it, the ones used longest ago go, once
    /// a start, after Maru's first frame.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Frosted backdrop space", "How much disk space the saved frosted backdrops may use. The ones used longest ago are removed first.", Min = 20, Max = 2000, Step = 20, Unit = "MB", Tier = SettingTier.Tester)]
    public int BlurCacheMb { get; init; } = 200;
}

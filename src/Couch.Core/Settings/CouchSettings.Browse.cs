namespace Couch.Core.Settings;

// More ways to find something to watch. Not yet
// approved at the TV, so off by default.
public sealed partial class CouchSettings
{
    /// <summary>
    /// The films and shows grids' Sort sheet also offers "Recently watched" (Plex's "Last
    /// viewed") and, for films, "Shortest first" (Couch.Media MediaSortOrder). Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "More ways to sort", "Films and shows can also be sorted by when you last watched them, and films by length.", Tier = SettingTier.More)]
    public bool MoreMediaSortOrders { get; init; }
}

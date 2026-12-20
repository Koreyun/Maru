using Couch.Media.Data;

namespace Couch.Media.Browse;

/// <summary>
/// Hide spoilers, as Plex's Hide spoilers does: an episode not watched yet keeps its still blurred
/// and its synopsis unsaid, so scrolling down a season gives nothing away. One already watched,
/// or started (you have seen how it begins), shows as before.
/// </summary>
public static class Spoilers
{
    /// <summary>True when an episode in <paramref name="state"/> keeps its still and synopsis
    /// hidden.</summary>
    public static bool Hidden(bool setting, PlayState state) =>
        setting && !state.Watched && state.ResumeSeconds is null;
}

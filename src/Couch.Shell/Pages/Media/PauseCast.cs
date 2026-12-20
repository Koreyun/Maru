using System.Collections.Generic;
using System.Linq;
using Couch.Media.Data;

namespace Couch.Shell.Pages.Media;

/// <summary>The pause screen's cast lines, in sentence case like every line on screen.</summary>
public static class PauseCast
{
    /// <summary>"Starring Sigourney Weaver, Tom Skerritt and John Hurt".</summary>
    public static string Starring(IReadOnlyList<CastLink> cast)
    {
        var names = cast.Select(c => c.Name).ToList();
        return "Starring " + (names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1]);
    }

    /// <summary>"Also in your library: Sigourney Weaver in Avatar and Ghostbusters · Tom Skerritt in Top Gun" (two people at most); null when none.</summary>
    public static string? AlsoIn(IReadOnlyList<CastLink> cast)
    {
        var parts = cast.Where(c => c.AlsoIn.Count > 0).Take(2)
            .Select(c => c.Name + " in " + (c.AlsoIn.Count == 1 ? c.AlsoIn[0].Title : string.Join(", ", c.AlsoIn.Take(c.AlsoIn.Count - 1).Select(w => w.Title)) + " and " + c.AlsoIn[^1].Title))
            .ToList();
        return parts.Count == 0 ? null : "Also in your library: " + string.Join(" · ", parts);
    }
}

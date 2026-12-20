namespace Couch.Media.Subtitles;

/// <summary>
/// The order results are shown in, and which one an automatic fetch takes: made for this exact
/// file (hash match) first, then the most downloaded (the crowd's verdict on timing and quality),
/// then the one whose hearing-impaired lines fit the person's preference. Ties keep the
/// service's own order (stable), so the list does not shuffle between two searches.
/// </summary>
public static class SubtitleRanking
{
    public static IReadOnlyList<SubtitleResult> Rank(IEnumerable<SubtitleResult> results, bool preferHearingImpaired) =>
        results
            .Select((r, i) => (r, i))
            .OrderByDescending(x => x.r.HashMatch)
            .ThenByDescending(x => x.r.DownloadCount)
            .ThenByDescending(x => x.r.HearingImpaired == preferHearingImpaired)
            .ThenBy(x => x.i)
            .Select(x => x.r)
            .ToList();

    /// <summary>What an automatic fetch may take: only a hash match, never a guess (a wrong cut's timing is worse than none).</summary>
    public static SubtitleResult? BestHashMatch(IEnumerable<SubtitleResult> results, bool preferHearingImpaired) =>
        Rank(results.Where(r => r.HashMatch && !r.MachineTranslated && !r.AiTranslated && !r.ForeignPartsOnly), preferHearingImpaired).FirstOrDefault();

    /// <summary>
    /// The release name as the list shows it: dots and underscores to spaces, the file extension
    /// gone, cut to <paramref name="max"/> characters at a word with an ellipsis.
    /// </summary>
    public static string TrimRelease(string? release, int max = 60)
    {
        if (string.IsNullOrWhiteSpace(release)) return "";
        string r = release.Trim();
        foreach (var ext in new[] { ".srt", ".sub", ".ass", ".ssa", ".vtt", ".mkv", ".mp4", ".avi" })
            if (r.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) r = r[..^ext.Length];
        r = r.Replace('.', ' ').Replace('_', ' ');
        while (r.Contains("  ", StringComparison.Ordinal)) r = r.Replace("  ", " ", StringComparison.Ordinal);
        r = r.Trim();
        if (r.Length <= max) return r;
        int cut = r.LastIndexOf(' ', max - 1);
        return (cut > max / 2 ? r[..cut] : r[..(max - 1)]).TrimEnd() + "…";
    }
}

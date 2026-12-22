using System.Text.RegularExpressions;

namespace Couch.Media.Versions;

/// <summary>
/// The quality badges a film or episode shows beside its year (visual upgrade 6, as the Apple TV
/// app sets them): "4K", the best HDR kind, and an object-sound track ("Dolby Atmos", "DTS:X"),
/// read from the names of its files (FilmVersions.Parse for the picture). The best of any of its
/// versions, since the page is about the film; the version sheet tells them apart.
/// </summary>
public static class QualityBadges
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture;
    private const string L = @"(?<=^|[\s._\-\[\](){}])";
    private const string R = @"(?=$|[\s._\-\[\](){}])";

    private static readonly (Regex Pattern, string Name)[] Sounds =
    [
        (new(L + @"atmos" + R, Opt), "Dolby Atmos"),
        (new(L + @"dts[\s._\-:]?x" + R, Opt), "DTS:X"),
    ];

    /// <summary>The order HDR kinds are preferred in (the best first).</summary>
    private static readonly string[] HdrOrder = ["Dolby Vision", "HDR10+", "HDR10", "HDR", "HLG"];

    /// <summary>Whether a badge is about the sound ("Dolby Atmos"), not the picture.</summary>
    public static bool IsSound(string badge) => Sounds.Any(s => s.Name == badge);

    public static IReadOnlyList<string> For(IEnumerable<(string Path, long Size)> files)
    {
        var list = files.ToList();
        var infos = list.Select(f => FilmVersions.Parse(f.Path, f.Size)).ToList();
        var badges = new List<string>();
        if (infos.Any(i => i.Height >= 2000)) badges.Add("4K");
        if (infos.Select(i => i.Hdr).OfType<string>().OrderBy(h => Array.IndexOf(HdrOrder, h) is var k && k >= 0 ? k : HdrOrder.Length).FirstOrDefault() is { } hdr)
            badges.Add(hdr);
        foreach (var (pattern, name) in Sounds)
            if (list.Any(f => pattern.IsMatch(Path.GetFileNameWithoutExtension(f.Path)))) { badges.Add(name); break; }
        return badges;
    }
}

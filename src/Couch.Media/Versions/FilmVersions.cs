using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Couch.Media.Data;

namespace Couch.Media.Versions;

/// <summary>
/// What a file's name says about one version of a film: its
/// resolution (the picture's height), its HDR kind, its edition and the file's size. Any part may
/// be unknown; the screen leaves out what is.
/// </summary>
public sealed record VersionInfo(int? Height, string? Hdr, string? Edition, long Size)
{
    public static readonly VersionInfo Unknown = new(null, null, null, 0);

    /// <summary>"4K", "1080p", "720p", "SD", or null when the name does not say.</summary>
    public string? Resolution => Height switch
    {
        null => null,
        >= 2000 => "4K",
        >= 1400 => "1440p",
        >= 1000 => "1080p",
        >= 700 => "720p",
        _ => "SD",
    };

    /// <summary>"4K · Dolby Vision · Extended edition", the parts known, or null when none is.</summary>
    public string? Label
    {
        get
        {
            var parts = new[] { Resolution, Hdr, Edition }.Where(p => p is not null).ToList();
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    /// <summary>"58.2 GB", "700 MB": the file's size, as the version sheet shows it.</summary>
    public string SizeText => FilmVersions.Size(Size);
}

/// <summary>
/// The rules for several versions of one film. Pure, so they are
/// tested without a database:
/// <list type="bullet">
/// <item>Files of one film split into versions (<see cref="Split"/>): the parts of a stacked
/// film (cd1, part 2) in one folder are one version; every other file is a version of its own.</item>
/// <item>Film rows that are one film (<see cref="Group{T}"/>): the same TMDB id, or the same
/// title (edition words at its end aside) and year, unless two different TMDB ids say otherwise.</item>
/// <item>The version A plays (<see cref="Preferred{T}"/>): the one played last, else the highest
/// resolution, then HDR, then the largest file.</item>
/// <item>What a name says (<see cref="Parse"/>): resolution, HDR and edition.</item>
/// </list>
/// </summary>
public static class FilmVersions
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture;

    // Word edges in release names: start, end, or a separator (space . _ - [ ] ( ) { }).
    private const string L = @"(?<=^|[\s._\-\[\](){}])";
    private const string R = @"(?=$|[\s._\-\[\](){}])";

    private static readonly (Regex Pattern, int Height)[] Heights =
    [
        (new(L + @"2160[pi]" + R, Opt), 2160),
        (new(L + @"1440p" + R, Opt), 1440),
        (new(L + @"1080[pi]" + R, Opt), 1080),
        (new(L + @"720[pi]" + R, Opt), 720),
        (new(L + @"576[pi]" + R, Opt), 576),
        (new(L + @"480[pi]" + R, Opt), 480),
        // The words only when no number is given: "1080p.UHD.BluRay" is a 1080p film made from a 4K disc.
        (new(L + @"(4k|uhd)" + R, Opt), 2160),
        (new(L + @"fhd" + R, Opt), 1080),
    ];

    // Most specific first: "HDR10+" before "HDR10" before "HDR".
    private static readonly (Regex Pattern, string Name)[] HdrKinds =
    [
        (new(L + @"(dv|dovi|dolby[\s._\-]?vision)" + R, Opt), "Dolby Vision"),
        (new(L + @"(hdr10\+|hdr10plus|hdr10p)" + "(?=$|[\\s._\\-\\[\\](){}])", Opt), "HDR10+"),
        (new(L + @"hdr10" + R, Opt), "HDR10"),
        (new(L + @"hlg" + R, Opt), "HLG"),
        (new(L + @"hdr" + R, Opt), "HDR"),
    ];

    // Kodi's and Plex's own naming: "Alien (1979) {edition-Director's Cut}.mkv".
    private static readonly Regex EditionTag = new(@"\{edition-(?<e>[^}]+)\}", Opt);

    private static readonly (Regex Pattern, string Name)[] Editions =
    [
        (new(L + @"extended[\s._\-]?(cut|edition|version)?" + R, Opt), "Extended edition"),
        (new(L + @"director'?s[\s._\-]?(cut|edition)" + R, Opt), "Director's cut"),
        (new(L + @"theatrical([\s._\-]?(cut|edition|version))?" + R, Opt), "Theatrical cut"),
        (new(L + @"final[\s._\-]?cut" + R, Opt), "Final cut"),
        (new(L + @"ultimate[\s._\-]?(cut|edition)" + R, Opt), "Ultimate edition"),
        (new(L + @"special[\s._\-]?edition" + R, Opt), "Special edition"),
        (new(L + @"(\d+(st|nd|rd|th)[\s._\-]?)?anniversary([\s._\-]?edition)?" + R, Opt), "Anniversary edition"),
        (new(L + @"collector'?s[\s._\-]?edition" + R, Opt), "Collector's edition"),
        (new(L + @"criterion([\s._\-]?(collection|edition))?" + R, Opt), "Criterion"),
        (new(L + @"imax([\s._\-]?(edition|version))?" + R, Opt), "IMAX"),
        (new(L + @"remastered" + R, Opt), "Remastered"),
        (new(L + @"unrated" + R, Opt), "Unrated"),
        (new(L + @"uncut" + R, Opt), "Uncut"),
    ];

    /// <summary>
    /// What a file's name (and, for the edition, its folder's name) says about this version. Kept
    /// per path and size (the films list asks for every version each time it is built, on the
    /// interface thread; the name's twenty-odd patterns are matched once), up to
    /// <see cref="ParsedKept"/> files, then started afresh.
    /// </summary>
    public static VersionInfo Parse(string path, long size)
    {
        if (Parsed.TryGetValue((path, size), out var known)) return known;
        var info = ParseName(path, size);
        if (Parsed.Count >= ParsedKept) Parsed.Clear();
        Parsed[(path, size)] = info;
        return info;
    }

    /// <summary>The most file names <see cref="Parse"/> keeps (a library of films and their versions fits many times).</summary>
    public const int ParsedKept = 20_000;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, long), VersionInfo> Parsed = new();

    private static VersionInfo ParseName(string path, long size)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string folder = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
        int? height = null;
        foreach (var (pattern, h) in Heights)
            if (pattern.IsMatch(name)) { height = h; break; }
        string? hdr = null;
        foreach (var (pattern, n) in HdrKinds)
            if (pattern.IsMatch(name)) { hdr = n; break; }
        string? edition = Edition(name) ?? Edition(folder);
        return new VersionInfo(height, hdr, edition, size);
    }

    /// <summary>The edition a name gives, sentence case ("Extended edition", "Director's cut"), or null.</summary>
    public static string? Edition(string name)
    {
        if (EditionTag.Match(name) is { Success: true } tag)
        {
            string text = tag.Groups["e"].Value.Trim();
            if (text.Length == 0) return null;
            // A known edition reads in Maru's words; anything else as written, sentence case.
            foreach (var (pattern, n) in Editions)
                if (pattern.IsMatch(text)) return n;
            return char.ToUpperInvariant(text[0]) + text[1..].ToLowerInvariant();
        }
        // A title that begins with the words ("Uncut Gems", "Final Cut (2022)") is no edition;
        // "Blade Runner Final Cut (1982)" still is, and so is a name that is only the words
        // ("Final Cut.mkv", a version folder "Director's Cut").
        foreach (var (pattern, n) in Editions)
            if (pattern.Matches(name).Any(m => m.Index > 0 || name[(m.Index + m.Length)..].Trim(' ', '.', '_', '-').Length == 0)) return n;
        return null;
    }

    /// <summary>
    /// A film's files as versions, each its parts in order: the parts of a stacked film (a part
    /// number from the name) in one folder are one version; every other file is a version of its
    /// own. Versions come in the files' order.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<MediaFile>> Split(IEnumerable<MediaFile> files)
    {
        var versions = new List<List<MediaFile>>();
        var stacks = new Dictionary<string, List<MediaFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.OrderBy(f => f.Part ?? 0).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (f.Part is null) { versions.Add([f]); continue; }
            string folder = Path.GetDirectoryName(f.Path) ?? "";
            if (!stacks.TryGetValue(folder, out var stack)) { stack = []; stacks[folder] = stack; versions.Add(stack); }
            stack.Add(f);
        }
        return [.. versions.Select(v => (IReadOnlyList<MediaFile>)v.OrderBy(f => f.Part ?? 0).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList())
            .OrderBy(v => v[0].Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Film rows that are one film: the same TMDB id, or the same <see cref="TitleKey"/> and year.
    /// Two rows with different TMDB ids are never one film, whatever their names say (a remake
    /// and the original). Groups keep the rows' order; the groups are in the order of their first row.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<T>> Group<T>(IReadOnlyList<T> films, Func<T, int?> tmdbId, Func<T, string> title, Func<T, int?> year)
    {
        int n = films.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        var ids = films.Select(tmdbId).ToArray();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        void Union(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra == rb) return;
            // A group holds at most one TMDB id.
            if (ids[ra] is { } x && ids[rb] is { } y && x != y) return;
            if (rb < ra) (ra, rb) = (rb, ra);
            parent[rb] = ra;
            ids[ra] ??= ids[rb];
        }
        // The same TMDB id first, so a name never joins two ids that each have rows.
        foreach (var same in Enumerable.Range(0, n).Where(i => ids[i] is not null).GroupBy(i => ids[i]!.Value))
            foreach (int i in same.Skip(1)) Union(same.First(), i);
        foreach (var same in Enumerable.Range(0, n).GroupBy(i => TitleKey(title(films[i])) + "|" + year(films[i])?.ToString(CultureInfo.InvariantCulture)))
            foreach (int i in same.Skip(1)) Union(same.First(), i);
        return [.. Enumerable.Range(0, n).GroupBy(Find).OrderBy(g => g.Min()).Select(g => (IReadOnlyList<T>)g.Select(i => films[i]).ToList())];
    }

    /// <summary>
    /// A title as versions compare it: letters and digits only, lower case, with edition words at
    /// its end left off ("Blade Runner Final Cut" and "Blade.Runner" are both "blade runner").
    /// </summary>
    public static string TitleKey(string title)
    {
        string t = EditionTag.Replace(title, " ");
        // Edition words only at the end: a title can start with "Extended" or "Uncut".
        for (bool again = true; again;)
        {
            again = false;
            foreach (var (pattern, _) in Editions)
            {
                var m = pattern.Matches(t).LastOrDefault();
                if (m is not null && m.Index > 0 && t[(m.Index + m.Length)..].Trim(' ', '.', '_', '-', '(', ')', '[', ']').Length == 0)
                {
                    t = t[..m.Index];
                    again = true;
                }
            }
        }
        var sb = new StringBuilder();
        bool space = false;
        foreach (char c in t.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) { if (space && sb.Length > 0) sb.Append(' '); sb.Append(char.ToLowerInvariant(c)); space = false; }
            else space = true;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Which version A plays: the one played most recently, else the highest resolution, then one
    /// with HDR, then the largest file, then the first. -1 for none.
    /// </summary>
    public static int Preferred<T>(IReadOnlyList<T> versions, Func<T, VersionInfo> info, Func<T, DateTime?> lastPlayedUtc)
    {
        if (versions.Count == 0) return -1;
        var played = Enumerable.Range(0, versions.Count).Where(i => lastPlayedUtc(versions[i]) is not null).ToList();
        if (played.Count > 0) return played.MaxBy(i => lastPlayedUtc(versions[i])!.Value);
        return Enumerable.Range(0, versions.Count)
            .OrderByDescending(i => info(versions[i]).Height ?? 0)
            .ThenByDescending(i => info(versions[i]).Hdr is null ? 0 : 1)
            .ThenByDescending(i => info(versions[i]).Size)
            .ThenBy(i => i)
            .First();
    }

    /// <summary>"58.2 GB", "700 MB", "12 KB": a size the way a person reads it.</summary>
    public static string Size(long bytes)
    {
        const double K = 1024, M = K * 1024, G = M * 1024;
        return bytes switch
        {
            >= (long)G => (bytes / G).ToString(bytes >= 100 * G ? "0" : "0.0", CultureInfo.InvariantCulture) + " GB",
            >= (long)M => (bytes / M).ToString("0", CultureInfo.InvariantCulture) + " MB",
            _ => Math.Max(1, (long)Math.Ceiling(bytes / K)).ToString(CultureInfo.InvariantCulture) + " KB",
        };
    }
}

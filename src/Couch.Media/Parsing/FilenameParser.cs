using System.Text.RegularExpressions;

namespace Couch.Media.Parsing;

/// <summary>
/// Works out from a path alone whether a video file is a film or an episode, and its title,
/// year, season and episode numbers. The rules follow Kodi's defaults, ported as logic (not
/// code): the tvshowmatching and multi-episode expressions of xbmc/settings/AdvancedSettings.cpp,
/// the clean-string and clean-date-time expressions used by CUtil::CleanString (xbmc/Util.cpp),
/// the video stacking expressions, and the exclude-from-scan rules for samples, as applied by
/// CVideoInfoScanner (xbmc/video/VideoInfoScanner.cpp). Differences from Kodi are noted inline.
/// </summary>
public sealed class FilenameParser
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // Separator characters around tags and years, as in Kodi's clean strings.
    private const string Sep = @"[ _,.()\[\]\-]";

    // ---- what to ignore ----

    // Kodi's default excludefromscan: "-trailer" and "[!-._ \\/]sample[-._ \\/]".
    private static readonly Regex Sample = new(@"(^|[!\-._ \[(])sample([\-._ \])]|$)", Opt);

    // Plex/Jellyfin-style extras: "Alien-trailer.mkv", "Alien - behindthescenes.mkv".
    private static readonly Regex ExtraSuffix = new(
        @"[ ._]*-[ ._]*(trailer|featurette|behindthescenes|deleted|deletedscene|interview|scene|short|extra)s?$", Opt);

    private static readonly HashSet<string> ExtraFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "extras", "extra", "featurettes", "behind the scenes", "deleted scenes", "interviews",
        "scenes", "shorts", "trailers", "bonus", "sample", "samples", "extrafanart",
    };

    private static readonly HashSet<string> DiscFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "VIDEO_TS", "BDMV", "STREAM", "AUDIO_TS",
    };

    // ---- episodes ----

    // S01E02, s01.e02, S01 E02, S2024E05 (Kodi's first expression).
    private static readonly Regex SxxEyy = new(@"(?<![a-z0-9])s(?<s>[0-9]{1,4})[ ._x-]*e(?<e>[0-9]{1,4})(?![0-9])", Opt);

    // 1x02 (Kodi's second expression). The look-arounds keep 1920x1080 out.
    private static readonly Regex NxNN = new(@"(?<![a-z0-9])(?<s>[0-9]{1,2})x(?<e>[0-9]{2,3})(?![0-9a-wyz])", Opt);

    // "Season 1 Episode 2".
    private static readonly Regex SeasonEpisodeWords = new(@"season[ ._-]*(?<s>[0-9]{1,3})[ ._-]*episode[ ._-]*(?<e>[0-9]{1,4})(?![0-9])", Opt);

    // Kodi's multi-episode expression, applied to what follows the first match: E03, -E03,
    // -03, x03, _e03. Unlike Kodi, a number followed by p/i (1080p) is not taken as an episode.
    // Nor is "-4K". Also the whole number again, "S01E01-S01E02" and "S01E01.S01E02" (Kodi runs its
    // main expression over the rest of the name for these), and ".E02"; a bare number after a dot
    // stays part of the title or the tags.
    private static readonly Regex MoreEpisodes = new(@"^(?:[-_. ]*s(?<s>[0-9]{1,4})[ ._x-]*e|[-_. ]+e|[-_ex]+)(?<e>[0-9]{1,4})(?![0-9pik]|-?bit)", Opt);

    // A season folder: "Season 1", "Season.01", "Series 2", "Staffel 3", "S01"; "Specials" = 0.
    private static readonly Regex SeasonFolder = new(@"^(?:season|series|staffel|saison|temporada|s)[ ._-]*(?<s>[0-9]{1,3})$", Opt);
    private static readonly Regex SpecialsFolder = new(@"^specials?$", Opt);

    // Inside a season folder: "E02", "Ep 2", "Episode 2", "02 - Title", "02".
    private static readonly Regex EpisodeOnly = new(@"^(?:e|ep|episode)?[ ._-]*(?<e>[0-9]{1,3})(?![0-9])(?<rest>.*)$", Opt);

    // The same with the show's name in front: "Show - Ep05", "Show Episode 5", "Show.E05", and
    // "Show - 05", the way anime is named. Only inside a season folder, where every file is an episode.
    private static readonly Regex EpisodeWord = new(@"(?:^|[ ._-])(?:(?:ep|episode)[ ._-]*(?<e>[0-9]{1,3})|e(?<e>[0-9]{2,3}))(?![0-9])(?<rest>.*)$", Opt);
    private static readonly Regex EpisodeDash = new(@" - (?<e>[0-9]{1,3})(?:v[0-9])?(?=$|[ ._(\[])(?<rest>.*)$", Opt);
    // A name that starts with its number: "05 - Title", "05.Title", "05". "3 Body Problem - Ep05" does not.
    private static readonly Regex LeadingNumber = new(@"^[0-9]{1,3}(?: - |\.|$)", Opt);
    // "Show - 10 Years Later" among the specials: a title, not number 10.
    private static readonly Regex DashTitle = new(@"^ +[^\W\d_]", Opt);

    // "S.W.A.T", "E.T": the dots are the name's own.
    private static readonly Regex Initials = new(@"^(?:\p{L}\.)+\p{L}$", Opt);

    // A folder of several films by its own word.
    private static readonly Regex Collection = new(@"(?<![a-z])(?:films|movies|trilogy|quadrilogy|duology|collection|saga|anthology|box ?set|marathon|pack)(?![a-z])", Opt);
    private static readonly Regex PartNumber = new(@"[ ._-]*(?:cd|dvd|disc|disk|part|pt)[ ._-]*[0-9]{1,2}$", Opt);

    // ---- films ----

    // The years a show or a series of films ran: "(2008-2013)", "(2008\u20132013)", "(2008-)", "(2008-present)".
    private static readonly Regex YearRange = new(@"[(\[]\s*(?<y>19[0-9][0-9]|20[0-9][0-9])\s*[-\u2013\u2014]\s*(?:19[0-9][0-9]|20[0-9][0-9]|present)?\s*[)\]]", Opt);

    // "{tmdb-348}", "{edition-Final Cut}": Plex's and Jellyfin's tags (FilmVersions reads the edition).
    private static readonly Regex Braces = new(@"\{[^}]*\}", Opt);

    // Names that say nothing about the film: its folder does.
    private static readonly HashSet<string> Nameless = new(StringComparer.OrdinalIgnoreCase) { "movie", "film", "video", "main", "feature", "title" };

    // A year with a separator (or the start of the tail) around it. Kodi's cleandatetime takes
    // the last year; unlike Kodi, a year in the future ("Blade Runner 2049") is not taken.
    private static readonly Regex Year = new(@"(?<=" + Sep + @")(?<y>19[0-9][0-9]|20[0-9][0-9])(?=" + Sep + @"|$)", Opt);

    // Release tags; everything from the first one on is dropped (Kodi's first clean string,
    // trimmed of words that are also common in titles, such as "german", "limited" or "web").
    private static readonly Regex Junk = new(Sep + @"(ac3|aac|dts|dts-?hd|truehd|atmos|ddp?5|eac3|dd|remastered|divx|divx5|dsr|dsrip|dvd|dvd5|dvd9|dvdrip|dvdscr|dvdscreener|screener|dvdivx|cam|hdtv|hdrip|hdtvrip|multisubs|ntsc|ogg|ogm|pal|pdtv|proper|repack|rerip|r3|r5|bd5|svcd|read\.nfo|nfofix|unrated|extended|telesync|telecine|brrip|bdrip|bluray|blu-ray|bdremux|remux|480p|480i|576p|576i|720p|720i|1080p|1080i|2160p|4k|uhd|hdr|hdr10|dv|hrhd|hrhdtv|hddvd|x264|x265|h264|h265|hevc|avc|xvid|xvidvd|web-?dl|webrip|amzn|nf|dsnp|hmax|10bit|8bit|imax|criterion|directors\.cut|cd[1-9])(?=" + Sep + "|$)", Opt);

    // "[1999]": a year, not a release group's tag.
    private static readonly Regex BracketedYear = new(@"\[(?<y>19[0-9][0-9]|20[0-9][0-9])\]", Opt);

    // Release group tags in square brackets, Kodi's second clean string.
    private static readonly Regex Brackets = new(@"\[[^\]]*\]", Opt);

    // Kodi's stacking expressions: name cd1, name - disc 2, name.part3, name pt1.
    private static readonly Regex Stack = new(@"^(?<title>.*?)[ _.-]+(?<word>cd|dvd|disc|disk|part|pt)[ _.-]*(?<n>[0-9]{1,2})(?<rest>(?:" + Sep + ".*)?)$", Opt);

    /// <summary>Raised when names are read differently: the library is then read again once (MediaIndexer).</summary>
    public const int Rules = 1;

    private readonly int _maxYear;

    /// <param name="maxYear">The latest year a film can have; later "years" are part of the title. Default: next year.</param>
    public FilenameParser(int? maxYear = null) => _maxYear = maxYear ?? DateTime.UtcNow.Year + 1;

    /// <param name="path">The video file's full path.</param>
    /// <param name="root">The media folder it was found in, so that folder's own name is never taken as a title.</param>
    /// <param name="sharedFolder">Its folder holds several films (<see cref="HoldsSeveralFilms"/>), so the folder names none of them.</param>
    public ParsedMedia Parse(string path, string? root = null, bool sharedFolder = false)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        var folders = FoldersOf(path, root);
        string? parent = folders.Count > 0 ? folders[^1] : null;

        if (Ignore(name, folders) is { } reason)
            return new ParsedMedia { Kind = MediaKind.Ignored, Title = name, IgnoreReason = reason };

        return ParseEpisode(name, folders) ?? ParseFilm(name, sharedFolder ? null : parent);
    }

    /// <summary>
    /// A folder such as "Films 2023" or "The Matrix Trilogy (1999-2003)": several films, none of them
    /// called what the folder is. Named after it, all became copies of one film.
    /// </summary>
    /// <param name="names">The names of the video files right in it.</param>
    public bool HoldsSeveralFilms(string folder, IEnumerable<string> names)
    {
        string title = TitleAndYear(folder).Title;
        var films = names.Select(n => Path.GetFileNameWithoutExtension(n)!)
            .Where(n => Ignore(n, []) is null && ParseEpisode(n, [folder]) is null)
            .Select(n => ParseFilm(n, null).Title).ToList();
        if (films.Any(Nameless.Contains)) return false;
        // Accents, apostrophes and "The" do not count, nor do part numbers ("lotr pt1", "lotr pt2").
        string named = Metadata.TmdbClient.Normalize(title);
        var plain = films.Select(f => Metadata.TmdbClient.Normalize(PartNumber.Replace(f, ""))).Distinct().ToList();
        if (plain.Count < 2 || named.Length > 0 && plain.Any(f => f.StartsWith(named, StringComparison.Ordinal))) return false;
        if (YearRange.IsMatch(folder) || Collection.IsMatch(folder)) return true;
        // One film and what goes with it ("Matrix", "Matrix Making Of"): each starts with the shortest.
        string shortest = plain.MinBy(f => f.Length)!;
        return !plain.All(f => f.StartsWith(shortest, StringComparison.Ordinal));
    }

    /// <summary>The folder's name has a year at all: only then can it name a film.</summary>
    internal bool NamesAYear(string folder) => TitleAndYear(folder).Year is not null;

    // ---- ignore ----

    private string? Ignore(string name, IReadOnlyList<string> folders)
    {
        if (Sample.IsMatch(name)) return "sample";
        // "Extras\Season 1\Extras S01E01": a show that is called Extras, not a show's extras.
        bool ShowNamed(string folder) => SxxEyy.Match(name) is { Success: true } e
            && TitleAndYear(name[..e.Index]).Title.Equals(folder, StringComparison.OrdinalIgnoreCase);
        if (folders.FirstOrDefault(f => ExtraFolders.Contains(f) && !ShowNamed(f)) is { } extras) return $"in an extras folder ({extras})";
        if (folders.FirstOrDefault(DiscFolders.Contains) is { } disc) return $"part of a disc structure ({disc})";
        if (ExtraSuffix.Match(name) is { Success: true } m) return $"extra ({m.Groups[1].Value.ToLowerInvariant()})";
        if (name.Equals("trailer", StringComparison.OrdinalIgnoreCase)) return "extra (trailer)";
        return null;
    }

    // ---- episodes ----

    private ParsedMedia? ParseEpisode(string name, IReadOnlyList<string> folders)
    {
        Match? m = null;
        Regex? more = null;
        foreach (var (regex, follow) in new (Regex, Regex?)[] { (SxxEyy, MoreEpisodes), (NxNN, MoreEpisodes), (SeasonEpisodeWords, null) })
        {
            var candidate = regex.Match(name);
            if (candidate.Success) { m = candidate; more = follow; break; }
        }

        int? folderSeason = folders.Count > 0 ? SeasonOf(folders[^1]) : null;

        int season;
        var episodes = new List<int>();
        string before, after;
        if (m is not null)
        {
            season = int.Parse(m.Groups["s"].Value);
            episodes.Add(int.Parse(m.Groups["e"].Value));
            before = name[..m.Index];
            after = name[(m.Index + m.Length)..];
            if (more is not null) after = ReadMoreEpisodes(after, episodes, season);
        }
        else if (folderSeason is { } ws && InSeasonFolder(name, ws) is { } found)
        {
            season = ws;
            episodes.Add(int.Parse(found.Match.Groups["e"].Value));
            before = found.Name[..found.Match.Index];
            after = found.Match.Groups["rest"].Value;
        }
        else if (folderSeason is { } fs && EpisodeOnly.Match(name) is { Success: true } e)
        {
            season = fs;
            episodes.Add(int.Parse(e.Groups["e"].Value));
            before = "";
            after = e.Groups["rest"].Value;
        }
        else
        {
            return null;
        }

        // The show: the folder above a season folder is the most reliable; then the name before
        // the episode number; then the folder the file is in.
        string? showFolder = folderSeason is not null
            ? (folders.Count > 1 ? folders[^2] : null)
            : (folders.Count > 0 ? folders[^1] : null);

        var (fromName, yearFromName) = TitleAndYear(before);
        string title;
        int? year;
        if (folderSeason is not null && showFolder is not null)
        {
            (title, year) = TitleAndYear(showFolder);
            year ??= yearFromName;
        }
        else if (fromName.Length > 0)
        {
            (title, year) = (fromName, yearFromName);
        }
        else if (showFolder is not null)
        {
            (title, year) = TitleAndYear(showFolder);
        }
        else
        {
            (title, year) = ("", null);
        }

        string episodeTitle = Clean(after);
        return new ParsedMedia
        {
            Kind = MediaKind.Episode,
            Title = title,
            Year = year,
            Season = season,
            Episodes = episodes,
            EpisodeTitle = episodeTitle.Length > 0 ? episodeTitle : null,
        };
    }

    /// <summary>"Show - Ep05" or "Show - 05", whichever comes first in the name; null when the name starts with its number.</summary>
    private static (string Name, Match Match)? InSeasonFolder(string name, int season)
    {
        string bare = Brackets.Replace(name, " ");
        if (LeadingNumber.IsMatch(bare.TrimStart())) return null;
        var word = EpisodeWord.Match(bare);
        var dash = EpisodeDash.Match(bare);
        if (dash.Success && season == 0 && DashTitle.IsMatch(dash.Groups["rest"].Value)) dash = Match.Empty;
        return (word.Success, dash.Success) switch
        {
            (true, true) => (bare, word.Index <= dash.Index ? word : dash),
            (true, false) => (bare, word),
            (false, true) => (bare, dash),
            _ => null,
        };
    }

    private static string ReadMoreEpisodes(string after, List<int> episodes, int season)
    {
        while (true)
        {
            var next = MoreEpisodes.Match(after);
            if (!next.Success) return after;
            int n = int.Parse(next.Groups["e"].Value);
            if (next.Groups["s"].Success && int.Parse(next.Groups["s"].Value) != season) return after;
            // Kodi takes any number; only a later episode is taken here, so "S01E05 - 1" (a
            // title starting with a number) stays a title.
            if (n <= episodes[^1] || n > episodes[^1] + 50) return after;
            episodes.Add(n);
            after = after[next.Length..];
        }
    }

    internal static int? SeasonOf(string folder)
    {
        if (SpecialsFolder.IsMatch(folder.Trim())) return 0;
        var m = SeasonFolder.Match(folder.Trim());
        return m.Success ? int.Parse(m.Groups["s"].Value) : null;
    }

    // ---- films ----

    private static readonly Regex HalfOfAFilm = new(@"^(?<film>.*?)[ _.-]+(?<word>cd|dvd|disc|disk|part|pt)[ _.-]*[0-9]{1,2}$", Opt);

    /// <summary>
    /// The film a file is one half of, for the .nfo and pictures the halves share ("Lawrence of
    /// Arabia (1962) cd1" -> "Lawrence of Arabia (1962)"), or null. "The Godfather Part 2" is a film
    /// of its own, as <see cref="Parse"/> reads it: "part" counts only after a year.
    /// </summary>
    public static string? SharedName(string name) =>
        HalfOfAFilm.Match(name) is { Success: true } m && m.Groups["film"].Value is { Length: > 0 } film
        && (!m.Groups["word"].Value.StartsWith('p') && !m.Groups["word"].Value.StartsWith('P') || Year.Matches(film).Any(y => y.Index > 1)) ? film : null;

    private ParsedMedia ParseFilm(string name, string? parent)
    {
        int? part = null;
        string stackName = name;
        var stack = Stack.Match(name);
        if (stack.Success)
        {
            bool unambiguous = stack.Groups["word"].Value.ToLowerInvariant() is "cd" or "disc" or "disk" or "dvd";
            // "Deathly Hallows Part 1 (2010)": a part word before the year is part of the title.
            bool afterYear = FindYear(stack.Groups["title"].Value) is not null;
            bool yearAfter = Year.IsMatch(" " + stack.Groups["rest"].Value);
            if ((unambiguous || afterYear) && !yearAfter && stack.Groups["title"].Value.Length > 0)
            {
                part = int.Parse(stack.Groups["n"].Value);
                stackName = stack.Groups["title"].Value;
            }
        }

        var (title, year) = TitleAndYear(stackName);

        // A file with no year inside a folder that has one ("Alien (1979)\movie.mkv"): the
        // folder names the film. Kodi does this with "use folder names".
        if (year is null && parent is not null && (!YearRange.IsMatch(parent) || Nameless.Contains(title)))
        {
            var (folderTitle, folderYear) = TitleAndYear(parent);
            if (folderYear is not null && folderTitle.Length > 0)
                (title, year) = (folderTitle, folderYear);
        }

        if (title.Length == 0) title = name;
        return new ParsedMedia { Kind = MediaKind.Film, Title = title, Year = year, Part = part };
    }

    // ---- shared ----

    /// <summary>A cleaned title and the year in it, if any.</summary>
    internal (string Title, int? Year) TitleAndYear(string raw)
    {
        // Only a year that can be the film's, after its name: any other goes with its brackets.
        raw = YearRange.Replace(raw, m => $"({m.Groups["y"].Value})");
        string s = Brackets.Replace(BracketedYear.Replace(raw, m =>
            int.Parse(m.Groups["y"].Value) <= _maxYear && Clean(raw[..m.Index]).Length > 0 ? $"({m.Groups["y"].Value})" : " "), " ");
        var y = FindYear(s);
        if (y is { } found)
        {
            string title = Clean(s[..found.Index]);
            if (title.Length > 0) return (title, found.Year);
        }
        return (Clean(s), null);
    }

    private (int Index, int Year)? FindYear(string s)
    {
        // The last plausible year that has something before it.
        foreach (Match m in Year.Matches(s).Reverse())
        {
            int year = int.Parse(m.Groups["y"].Value);
            if (year > _maxYear) continue;
            if (m.Index == 0 || Clean(s[..m.Index]).Length == 0) continue;
            return (m.Index, year);
        }
        return null;
    }

    /// <summary>Drops release tags and turns separators into spaces.</summary>
    internal static string Clean(string raw)
    {
        string s = Brackets.Replace(Braces.Replace(raw, " "), " ");
        var junk = Junk.Match(s);
        if (junk.Success && junk.Index > 0) s = s[..junk.Index];
        else if (junk.Success && junk.Index == 0) s = "";

        s = s.Replace('_', ' ');
        // Kodi turns dots into spaces only when the name has no spaces, so "Mr. Robot" keeps
        // its dot while "Mr.Robot.S01E01" becomes "Mr Robot".
        // What a group's tag in front left behind is not a space in the name.
        s = s.Trim(' ', '-', '.');
        if (!s.Contains(' ') && !Initials.IsMatch(s)) s = s.Replace('.', ' ');
        s = Regex.Replace(s, @"\(\s*\)", " ");
        s = Regex.Replace(s, @"\s+", " ");
        s = s.Trim(' ', '-', '.', ',', '(', '[', ')', ']');
        // Decorations people put in front of names, such as "▶ Sinners" or "★ Film": symbols
        // and punctuation before the first letter or digit are not part of the title.
        int first = 0;
        while (first < s.Length && !char.IsLetterOrDigit(s[first])) first++;
        return first < s.Length ? s[first..].TrimEnd() : s;
    }

    private static List<string> FoldersOf(string path, string? root)
    {
        string? dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return [];
        if (root is not null)
        {
            string r = root.TrimEnd('\\', '/');
            if (dir.StartsWith(r, StringComparison.OrdinalIgnoreCase)) dir = dir[r.Length..];
            else root = null;
        }
        var parts = dir.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).ToList();
        // Without a root, a drive ("D:") or share ("\\nas\films") is never a title.
        if (root is null && parts.Count > 0 && parts[0].EndsWith(':')) parts.RemoveAt(0);
        if (root is null && path.StartsWith(@"\\") && parts.Count >= 2) parts.RemoveRange(0, 2);
        return parts;
    }
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Couch.Media.Playback;

/// <summary>What a skippable chapter is.</summary>
public enum SkipKind
{
    /// <summary>Opening titles or theme song: "Skip intro" jumps to the chapter's end.</summary>
    Intro,
    /// <summary>"Previously on...": "Skip recap" jumps to the chapter's end.</summary>
    Recap,
    /// <summary>End credits: on an episode with one after it, "Skip credits" plays the next.</summary>
    Credits,
}

/// <summary>A chapter that can be skipped: from <see cref="Start"/> to <see cref="End"/> (the next chapter's start, or the end of the file).</summary>
public sealed record SkipSpan(SkipKind Kind, TimeSpan Start, TimeSpan End, string Title)
{
    public bool Contains(TimeSpan position) => position >= Start && position < End;
}

/// <summary>
/// Skip intro from chapter names, as Kodi's skip add-ons and Plex do when there are no markers:
/// a chapter whose whole name is one of the known names for an opening, a recap or the end
/// credits (in English and the languages films here come in) can be skipped. Only whole names
/// count, after case, accents, a number ("OP1", "Opening 2", "01 - Intro") and punctuation are
/// set aside: "Opening Night" or "The Intro Lesson" are story chapters and stay. Chapters named
/// "Chapter 3" never match.
/// </summary>
public static class IntroChapters
{
    /// <summary>Spans shorter than this are not offered (a stray marker a second long is not an intro).</summary>
    public static readonly TimeSpan MinimumLength = TimeSpan.FromSeconds(5);

    /// <summary>
    /// An opening or a recap longer than this holds story too ("Opening" as the name of a long first
    /// chapter), and one with no chapter after it would skip to the end of the film: not offered.
    /// </summary>
    public static readonly TimeSpan MaximumOpening = TimeSpan.FromMinutes(5);

    private static readonly string[] IntroNames =
    [
        "intro", "introduction", "opening", "op", "opening credits", "opening titles", "opening title", "opening song",
        "opening theme", "title sequence", "main titles", "main title", "theme song",
        // German, French, Spanish, Italian, Portuguese, Dutch, Swedish, Russian, Japanese, Korean, Chinese
        "vorspann", "titelsequenz", "generique", "generique de debut", "generique d'ouverture", "ouverture",
        "apertura", "cabecera", "secuencia de titulos", "sigla", "sigla iniziale", "abertura", "intro inicial",
        "begintitels", "förtexter", "вступление", "заставка", "опенинг", "オープニング", "オープニングテーマ", "오프닝", "片头", "片頭", "片头曲",
    ];

    private static readonly string[] RecapNames =
    [
        "recap", "previously", "previously on", "last time", "last time on", "summary",
        "rückblick", "was bisher geschah", "precedemment", "precedemment dans", "resume", "anteriormente", "resumen",
        "riassunto", "nelle puntate precedenti", "anteriormente em", "eerder", "ранее", "前回のあらすじ", "あらすじ", "지난 이야기", "前情提要",
    ];

    private static readonly string[] CreditsNames =
    [
        "credits", "end credits", "ending credits", "closing credits", "end titles", "ending", "ending song", "ending theme",
        "ed", "outro", "closing",
        "abspann", "generique de fin", "creditos", "creditos finales", "titoli di coda", "creditos finais", "aftiteling",
        "eftertexter", "титры", "финальные титры", "エンディング", "エンディングテーマ", "엔딩", "片尾", "片尾曲",
    ];

    private static Dictionary<string, SkipKind> Build()
    {
        var d = new Dictionary<string, SkipKind>(StringComparer.Ordinal);
        foreach (var n in IntroNames) d[Normalise(n)] = SkipKind.Intro;
        foreach (var n in RecapNames) d[Normalise(n)] = SkipKind.Recap;
        foreach (var n in CreditsNames) d[Normalise(n)] = SkipKind.Credits;
        return d;
    }

    // "01 - ", "1. ", "Chapter 3: " in front; "1", " #2", " (part 1)" behind.
    private static readonly Regex LeadingNumber = new(@"^(?:chapter\s*)?\d{1,3}\s*[-.:)]?\s+", RegexOptions.CultureInvariant);
    private static readonly Regex TrailingNumber = new(@"\s*(?:#|no\.?|part)?\s*\d{1,2}$", RegexOptions.CultureInvariant);
    private static readonly Regex Punctuation = new(@"[\s_\-–—.:,!?""()\[\]…]+", RegexOptions.CultureInvariant);

    // After the expressions above: Build normalises with them (static fields start in order).
    private static readonly Dictionary<string, SkipKind> Names = Build();

    /// <summary>Lower case, no accents, punctuation as single spaces, numbers before and after set aside.</summary>
    public static string Normalise(string name)
    {
        string s = name.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(s.Length);
        foreach (char c in s)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) b.Append(c);
        s = Punctuation.Replace(b.ToString().Normalize(NormalizationForm.FormC), " ").Trim();
        s = LeadingNumber.Replace(s, "");
        // "op1", "ed2": the number is glued on.
        s = TrailingNumber.Replace(s, "").Trim();
        return s;
    }

    /// <summary>The kind of chapter a name means, or null for a story chapter (or no name).</summary>
    public static SkipKind? Classify(string? title) =>
        title is { Length: > 0 } t && Names.TryGetValue(Normalise(t), out var kind) ? kind : null;

    /// <summary>Every skippable chapter of a file, in order. A chapter ends where the next starts, the last at <paramref name="duration"/> (unknown: not offered).</summary>
    public static IReadOnlyList<SkipSpan> Find(IReadOnlyList<Chapter> chapters, TimeSpan? duration)
    {
        var list = new List<SkipSpan>();
        for (int i = 0; i < chapters.Count; i++)
        {
            if (Classify(chapters[i].Title) is not { } kind) continue;
            TimeSpan? end = i + 1 < chapters.Count ? chapters[i + 1].Start : duration;
            if (end is not { } e || e - chapters[i].Start < MinimumLength) continue;
            if (kind != SkipKind.Credits && (i + 1 == chapters.Count || e - chapters[i].Start > MaximumOpening)) continue;
            list.Add(new SkipSpan(kind, chapters[i].Start, e, chapters[i].Title!));
        }
        return list;
    }

    /// <summary>The span playing at <paramref name="position"/>, or null.</summary>
    public static SkipSpan? At(IReadOnlyList<SkipSpan> spans, TimeSpan position) => spans.FirstOrDefault(s => s.Contains(position));
}

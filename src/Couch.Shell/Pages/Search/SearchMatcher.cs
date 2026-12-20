using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Couch.Shell.Pages.Search;

/// <summary>
/// Text as search compares it: lower case, accents removed (Pokémon = pokemon), a few letters
/// spelled out (ß = ss, æ = ae, ø = o), and every run of punctuation or space one space
/// ("Spider-Man: Miles Morales" = "spider man miles morales"). "&amp;" reads as "and".
/// </summary>
public static class SearchText
{
    private static readonly Dictionary<char, string> Spelled = new()
    {
        ['ß'] = "ss", ['æ'] = "ae", ['œ'] = "oe", ['ø'] = "o", ['đ'] = "d", ['ð'] = "d",
        ['þ'] = "th", ['ł'] = "l", ['ı'] = "i", ['&'] = " and ",
    };

    public static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        bool space = true; // no leading space
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (Spelled.TryGetValue(c, out var s))
            {
                foreach (char d in s) Add(d);
                continue;
            }
            Add(c);
        }
        if (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        return sb.ToString().Normalize(NormalizationForm.FormC);

        void Add(char c)
        {
            if (char.IsLetterOrDigit(c)) { sb.Append(c); space = false; }
            else if (!space) { sb.Append(' '); space = true; }
        }
    }

    public static string[] Words(string folded) =>
        folded.Length == 0 ? [] : folded.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>How a title matched, best first.</summary>
public enum MatchKind
{
    /// <summary>The whole title ("hades" for Hades).</summary>
    Exact,
    /// <summary>The title starts with the query, spaces aside ("spiderm" for Spider-Man).</summary>
    Prefix,
    /// <summary>Every query word starts a title word, in order ("witcher 3" for The Witcher 3: Wild Hunt).</summary>
    WordsInOrder,
    /// <summary>Every query word starts a title word, in any order ("hunt witcher").</summary>
    Words,
    /// <summary>The query is the title's initials ("gow" for God of War, "rdr2" for Red Dead Redemption 2).</summary>
    Initials,
    /// <summary>The query is somewhere inside the title ("craft" for Minecraft).</summary>
    Contains,
    /// <summary>Close enough: a typo or two ("wticher", "halo infinte").</summary>
    Typo,
}

/// <summary>A match: its kind, then (lower is better) the typos it needed, which title word it starts at, the title's length.</summary>
public readonly record struct SearchMatch(MatchKind Kind, int Typos, int WordIndex, int TitleLength) : IComparable<SearchMatch>
{
    public int CompareTo(SearchMatch other)
    {
        int c = Kind.CompareTo(other.Kind);
        if (c != 0) return c;
        if ((c = Typos.CompareTo(other.Typos)) != 0) return c;
        if ((c = WordIndex.CompareTo(other.WordIndex)) != 0) return c;
        return TitleLength.CompareTo(other.TitleLength);
    }
}

/// <summary>
/// Whether a title matches what was typed, and how well. Both sides are folded first
/// (SearchText), so case, accents and punctuation never matter. Typo tolerance: a query word
/// of 4 to 7 letters may be one edit away from the start of a title word (a letter wrong,
/// missing, extra, or two swapped), 8 or more letters two edits; shorter words must be exact,
/// or nearly everything would match.
/// </summary>
public static class SearchMatcher
{
    public static int AllowedTypos(int length) => length >= 8 ? 2 : length >= 4 ? 1 : 0;

    public static SearchMatch? Match(string query, string title) =>
        Match(SearchText.Fold(query), new FoldedTitle(title));

    public static SearchMatch? Match(string foldedQuery, FoldedTitle title)
    {
        string q = foldedQuery;
        if (q.Length == 0 || title.Folded.Length == 0) return null;
        int length = title.Folded.Length;
        string qCompact = q.Replace(" ", "");

        if (title.Folded == q || title.Compact == qCompact) return new(MatchKind.Exact, 0, 0, length);
        if (title.Folded.StartsWith(q, StringComparison.Ordinal) || title.Compact.StartsWith(qCompact, StringComparison.Ordinal))
            return new(MatchKind.Prefix, 0, 0, length);

        var qWords = SearchText.Words(q);
        if (WordsInOrder(qWords, title.Words, out int first)) return new(MatchKind.WordsInOrder, 0, first, length);
        if (qWords.All(w => title.Words.Any(t => t.StartsWith(w, StringComparison.Ordinal))))
            return new(MatchKind.Words, 0, FirstWordStartingWith(qWords[0], title.Words), length);

        if (qWords.Length == 1 && qCompact.Length >= 2 && title.Words.Length >= 2 && title.Initials.StartsWith(qCompact, StringComparison.Ordinal))
            return new(MatchKind.Initials, 0, 0, length);

        int at = title.Compact.IndexOf(qCompact, StringComparison.Ordinal);
        if (qCompact.Length >= 2 && at >= 0) return new(MatchKind.Contains, 0, WordAt(title, at), length);

        // Typos: every query word near the start of some title word.
        int typos = 0, firstWord = int.MaxValue;
        foreach (var w in qWords)
        {
            int allowed = AllowedTypos(w.Length);
            int best = int.MaxValue, bestWord = -1;
            for (int i = 0; i < title.Words.Length; i++)
            {
                int d = PrefixDistance(w, title.Words[i], allowed);
                if (d < best) { best = d; bestWord = i; }
            }
            if (best > allowed) return null;
            typos += best;
            firstWord = Math.Min(firstWord, bestWord);
        }
        return new(MatchKind.Typo, typos, firstWord, length);
    }

    /// <summary>
    /// Fewest edits (change, insert, delete, swap two neighbours) that turn the query word into
    /// the start of the title word; stops early once it is over the limit.
    /// </summary>
    public static int PrefixDistance(string query, string word, int limit = int.MaxValue)
    {
        int n = query.Length, m = word.Length;
        // d[i, j]: query[..i] against word[..j]. Optimal string alignment (Damerau-Levenshtein, no re-edits).
        var d = new int[n + 1, m + 1];
        for (int i = 0; i <= n; i++) d[i, 0] = i;
        for (int j = 0; j <= m; j++) d[0, j] = j;
        for (int i = 1; i <= n; i++)
        {
            int rowMin = int.MaxValue;
            for (int j = 1; j <= m; j++)
            {
                int cost = query[i - 1] == word[j - 1] ? 0 : 1;
                int v = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && query[i - 1] == word[j - 2] && query[i - 2] == word[j - 1])
                    v = Math.Min(v, d[i - 2, j - 2] + 1);
                d[i, j] = v;
                rowMin = Math.Min(rowMin, v);
            }
            rowMin = Math.Min(rowMin, d[i, 0]);
            if (rowMin > limit) return rowMin;
        }
        // Any prefix of the word will do: the best of the last row.
        int best = int.MaxValue;
        for (int j = 0; j <= m; j++) best = Math.Min(best, d[n, j]);
        return best;
    }

    private static bool WordsInOrder(string[] query, string[] title, out int first)
    {
        first = -1;
        int t = 0;
        foreach (var w in query)
        {
            while (t < title.Length && !title[t].StartsWith(w, StringComparison.Ordinal)) t++;
            if (t == title.Length) return false;
            if (first < 0) first = t;
            t++;
        }
        return true;
    }

    private static int FirstWordStartingWith(string w, string[] title)
    {
        for (int i = 0; i < title.Length; i++)
            if (title[i].StartsWith(w, StringComparison.Ordinal)) return i;
        return 0;
    }

    private static int WordAt(FoldedTitle title, int compactIndex)
    {
        int seen = 0;
        for (int i = 0; i < title.Words.Length; i++)
        {
            seen += title.Words[i].Length;
            if (compactIndex < seen) return i;
        }
        return 0;
    }
}

/// <summary>A title folded once, so searching a big library does not fold it on every key press.</summary>
public sealed class FoldedTitle
{
    public FoldedTitle(string title)
    {
        Folded = SearchText.Fold(title);
        Words = SearchText.Words(Folded);
        Compact = string.Concat(Words);
        Initials = string.Concat(Words.Select(w => char.IsDigit(w[0]) ? w : w[..1]));
    }

    public string Folded { get; }
    public string[] Words { get; }
    public string Compact { get; }

    /// <summary>First letters of the words; numbers are kept whole ("red dead redemption 2" = "rdr2").</summary>
    public string Initials { get; }
}

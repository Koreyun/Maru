using System.Globalization;

namespace Couch.Core.Browse;

/// <summary>
/// What a row of a sorted grid holds, said over it: "A to C" by name, "2024 to 2019" by year, one
/// word when the whole row shares it.
/// </summary>
public static class RowRange
{
    /// <summary>The range from a row's first cover to its last, or null when either has nothing to say.</summary>
    public static string? Of(string? first, string? last) =>
        string.IsNullOrEmpty(first) || string.IsNullOrEmpty(last) ? null
        : string.Equals(first, last, StringComparison.CurrentCultureIgnoreCase) ? first
        : $"{first} to {last}";

    /// <summary>The letter or digit a name is found under: its first, without an accent, as a capital; null for a name with neither.</summary>
    public static string? Initial(string? name)
    {
        foreach (var rune in (name ?? "").Normalize(System.Text.NormalizationForm.FormD).EnumerateRunes())
            if (System.Text.Rune.IsLetterOrDigit(rune)) return System.Text.Rune.ToUpper(rune, CultureInfo.CurrentCulture).ToString();
        return null;
    }
}

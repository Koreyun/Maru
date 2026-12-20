using System.Globalization;
using Couch.Media.Playback;

namespace Couch.Media.Subtitles;

/// <summary>
/// Language codes between the player (ISO 639-2, "eng", as mpv and the settings write them) and
/// OpenSubtitles (ISO 639-1, lowercase, with its own "pt-br", "pt-pt", "zh-cn" and "zh-tw").
/// </summary>
public static class SubtitleLanguages
{
    // OpenSubtitles splits these two by region; a bare code means the European one.
    private static readonly Dictionary<string, string> Special = new(StringComparer.OrdinalIgnoreCase)
    {
        ["por"] = "pt-pt", ["pt"] = "pt-pt", ["pob"] = "pt-br", ["pt-br"] = "pt-br", ["pt-pt"] = "pt-pt",
        ["zho"] = "zh-cn", ["chi"] = "zh-cn", ["zh"] = "zh-cn", ["zh-cn"] = "zh-cn", ["zh-tw"] = "zh-tw",
        ["ger"] = "de", ["fre"] = "fr", ["dut"] = "nl", ["cze"] = "cs", ["gre"] = "el", ["per"] = "fa",
        ["rum"] = "ro", ["slo"] = "sk", ["ice"] = "is", ["arm"] = "hy", ["alb"] = "sq", ["baq"] = "eu",
        ["geo"] = "ka", ["mac"] = "mk", ["may"] = "ms", ["bur"] = "my", ["wel"] = "cy",
    };

    /// <summary>"eng" or "en" or "English" -> "en"; null for "auto", "none", blank or an unknown code.</summary>
    public static string? ToOpenSubtitles(string? code)
    {
        if (code is not { Length: > 0 } c) return null;
        c = c.Trim();
        if (c is TrackChoice.Automatic or TrackChoice.Off) return null;
        if (Special.TryGetValue(c, out var special)) return special;
        try
        {
            var culture = CultureInfo.GetCultureInfo(c);
            // Only a culture whose own code is the one asked for (ICU invents names for any well-formed code).
            if (string.Equals(culture.ThreeLetterISOLanguageName, c, StringComparison.OrdinalIgnoreCase)
                || string.Equals(culture.TwoLetterISOLanguageName, c, StringComparison.OrdinalIgnoreCase))
                return culture.TwoLetterISOLanguageName.ToLowerInvariant();
        }
        catch (CultureNotFoundException) { }
        var byName = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .FirstOrDefault(x => string.Equals(x.EnglishName, c, StringComparison.OrdinalIgnoreCase));
        return byName is { TwoLetterISOLanguageName.Length: 2 } ? byName.TwoLetterISOLanguageName.ToLowerInvariant() : null;
    }

    /// <summary>
    /// The languages to ask for: the SubtitleDownloadLanguages setting ("eng,fra"), or with "auto"
    /// the PreferredSubtitleLanguage setting, or English when neither names one. Never empty, no repeats.
    /// </summary>
    public static IReadOnlyList<string> ToAskFor(string? downloadSetting, string? preferredSubtitleLanguage)
    {
        var list = new List<string>();
        foreach (var part in (downloadSetting ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (ToOpenSubtitles(part) is { } code && !list.Contains(code)) list.Add(code);
        if (list.Count == 0 && ToOpenSubtitles(preferredSubtitleLanguage) is { } preferred) list.Add(preferred);
        if (list.Count == 0) list.Add("en");
        return list;
    }

    /// <summary>"en" -> "English", "pt-br" -> "Portuguese (Brazil)", for the results list.</summary>
    public static string Name(string code) => code.ToLowerInvariant() switch
    {
        "pt-br" => "Portuguese (Brazil)",
        "pt-pt" => "Portuguese",
        "zh-cn" => "Chinese (simplified)",
        "zh-tw" => "Chinese (traditional)",
        _ => MediaTrack.LanguageName(code),
    };

    /// <summary>The code the player gets for the track it adds (mpv shows tracks by it): "en" -> "eng".</summary>
    public static string ForPlayer(string code)
    {
        string two = code.Split('-')[0];
        try
        {
            var culture = CultureInfo.GetCultureInfo(two);
            return culture.ThreeLetterISOLanguageName is { Length: 3 } three ? three : two;
        }
        catch (CultureNotFoundException) { return two; }
    }
}

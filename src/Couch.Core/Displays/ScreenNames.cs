using System.Text;

namespace Couch.Core.Displays;

/// <summary>What is known about one screen when naming it for people.</summary>
/// <param name="ShortId">The short monitor ID (GSM5CE9) the settings use. Never shown.</param>
/// <param name="EdidName">The name the screen gives itself (its EDID "monitor name"), or null.</param>
/// <param name="Main">Windows' main display right now.</param>
/// <param name="Left">Its left edge on the desktop now, or null when it is not in use.</param>
public sealed record ScreenFacts(string ShortId, string? EdidName, bool Main = false, int? Left = null);

/// <summary>
/// Names for screens that people recognise ("LG UltraGear", "Hisense", "AOC screen") instead of
/// the short monitor IDs the settings keep (GSM5CE9, HEC002F). The ID stays in the settings and
/// the logs; screens only ever show these names. Pure: the EDID bytes and positions are read
/// elsewhere (Platform.Windows) and passed in.
/// </summary>
public static class ScreenNames
{
    /// <summary>
    /// The monitor name in an EDID block (the 18-byte descriptor tagged 0xFC), or null when the
    /// block is not an EDID or has no name. VESA E-EDID 1.4, section 3.10.3.
    /// </summary>
    public static string? FromEdid(ReadOnlySpan<byte> edid)
    {
        ReadOnlySpan<byte> header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        if (edid.Length < 128 || !edid[..8].SequenceEqual(header)) return null;
        for (int at = 54; at <= 108; at += 18)
        {
            var d = edid.Slice(at, 18);
            if (d[0] != 0 || d[1] != 0 || d[3] != 0xFC) continue;
            var text = new StringBuilder();
            foreach (byte b in d[5..])
            {
                if (b == 0x0A) break;
                if (b is >= 0x20 and < 0x7F) text.Append((char)b);
            }
            string name = text.ToString().Trim();
            return name.Length == 0 ? null : name;
        }
        return null;
    }

    /// <summary>
    /// The maker from the three-letter PNP code that starts a short ID (GSM is LG), or null for a
    /// code that is not in the list.
    /// </summary>
    public static string? Maker(string shortId)
    {
        if (shortId.Length < 3) return null;
        return shortId[..3].ToUpperInvariant() switch
        {
            "GSM" or "LGD" => "LG",
            "HEC" or "HSN" => "Hisense",
            "AOC" => "AOC",
            "SAM" or "SEC" => "Samsung",
            "SNY" => "Sony",
            "DEL" => "Dell",
            "ACI" or "AUS" => "ASUS",
            "ACR" => "Acer",
            "BNQ" => "BenQ",
            "HWP" or "HPN" => "HP",
            "LEN" => "Lenovo",
            "PHL" => "Philips",
            "MSI" => "MSI",
            "GBT" => "Gigabyte",
            "VSC" => "ViewSonic",
            "TCL" => "TCL",
            "VIZ" => "Vizio",
            "MEI" or "PAN" => "Panasonic",
            "SHP" => "Sharp",
            "TSB" => "Toshiba",
            "PHI" => "Philips",
            "NEC" => "NEC",
            "EIZ" => "EIZO",
            "IVM" => "iiyama",
            _ => null,
        };
    }

    /// <summary>One screen's name before any repeats are told apart.</summary>
    public static string Base(ScreenFacts s)
    {
        if (s.EdidName is { Length: > 0 } edid) return Tidy(edid);
        return Maker(s.ShortId) is { } maker ? maker + " screen" : "Screen";
    }

    /// <summary>
    /// A name for each screen, by short ID. Names that would repeat are told apart by place:
    /// "(main)" for Windows' main display, "(left)" or "(right)" by where the others sit, and a
    /// number only when nothing else tells them apart.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Friendly(IReadOnlyList<ScreenFacts> screens)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in screens.GroupBy(Base, StringComparer.OrdinalIgnoreCase))
        {
            var list = group.ToList();
            if (list.Count == 1) { names[list[0].ShortId] = group.Key; continue; }
            var main = list.FirstOrDefault(s => s.Main);
            if (main is not null) names[main.ShortId] = group.Key + " (main)";
            var rest = list.Where(s => !ReferenceEquals(s, main)).ToList();
            var placed = rest.Where(s => s.Left is not null).OrderBy(s => s.Left).ToList();
            if (placed.Count == 1 && main?.Left is { } mainLeft)
                names[placed[0].ShortId] = group.Key + (placed[0].Left < mainLeft ? " (left)" : " (right)");
            else if (placed.Count == 2)
            {
                names[placed[0].ShortId] = group.Key + " (left)";
                names[placed[1].ShortId] = group.Key + " (right)";
            }
            // Nothing else tells these apart: the first keeps the plain name, the rest are numbered.
            int n = main is null ? 1 : 2;
            foreach (var s in rest.Where(s => !names.ContainsKey(s.ShortId)).ToList())
            {
                names[s.ShortId] = n == 1 ? group.Key : $"{group.Key} {n}";
                n++;
            }
        }
        return names;
    }

    /// <summary>
    /// The name for one short ID: from the list when it is there, else the maker's screen
    /// ("Hisense screen"), so a screen Windows does not list right now is never shown as its ID.
    /// </summary>
    public static string For(string shortId, IReadOnlyDictionary<string, string>? known) =>
        shortId.Length == 0 ? "" : known is not null && known.TryGetValue(shortId, out var name) ? name : Base(new ScreenFacts(shortId, null));

    /// <summary>
    /// A screen's (or sound device's) own name as people write it: a word in capitals longer than
    /// three letters takes its brand's own casing when it is a known one ("LG ULTRAGEAR+" is
    /// "LG UltraGear+", "BENQ" is "BenQ") and one capital otherwise ("HISENSE" is "Hisense");
    /// short ones (LG, AOC, TV) and known acronyms (HDMI, OLED) stay. Symbols around a word
    /// ("+", "(") do not stop it being tidied.
    /// </summary>
    public static string Tidy(string edidName) => string.Join(' ', edidName
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(TidyWord));

    // Brand and product words that are not written with one capital, and acronyms that stay.
    private static readonly Dictionary<string, string> Casing = new(StringComparer.Ordinal)
    {
        ["ULTRAGEAR"] = "UltraGear", ["ULTRAFINE"] = "UltraFine", ["BENQ"] = "BenQ", ["NVIDIA"] = "NVIDIA",
        ["ASUS"] = "ASUS", ["HDMI"] = "HDMI", ["OLED"] = "OLED", ["QLED"] = "QLED", ["NEOQLED"] = "Neo QLED",
        ["IIYAMA"] = "iiyama", ["VIEWSONIC"] = "ViewSonic", ["THINKVISION"] = "ThinkVision", ["PROART"] = "ProArt",
        ["SMART"] = "Smart", ["ODYSSEY"] = "Odyssey", ["BRAVIA"] = "Bravia", ["ULED"] = "ULED", ["XBOX"] = "Xbox",
    };

    private static string TidyWord(string w)
    {
        int start = 0, end = w.Length;
        while (start < end && !char.IsLetterOrDigit(w[start])) start++;
        while (end > start && !char.IsLetterOrDigit(w[end - 1])) end--;
        string core = w[start..end];
        if (Casing.TryGetValue(core, out var cased)) return w[..start] + cased + w[end..];
        if (core.Length > 3 && core.All(c => char.IsLetter(c) && char.IsUpper(c)))
            return w[..start] + core[0] + core[1..].ToLowerInvariant() + w[end..];
        return w;
    }
}

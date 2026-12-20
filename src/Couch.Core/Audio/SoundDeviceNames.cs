using System.Text.RegularExpressions;
using Couch.Core.Session;

namespace Couch.Core.Audio;

/// <summary>
/// Short names for sound devices in lists read from the couch. Windows names a playback device
/// "Endpoint (Adapter)": "HISENSE (NVIDIA High Definition Audio)", "Headset (Xbox Wireless
/// Headset)", "Headphones (2- WH-1000XM4)". The part that tells devices apart is the endpoint when
/// the adapter is a sound chip, and the adapter otherwise; the full name cut to fit the row
/// ("Headset (Xbox...") said neither.
/// </summary>
public static partial class SoundDeviceNames
{
    private static readonly string[] SoundChips =
        ["High Definition Audio", "Realtek", "Audio Device", "AMD Audio", "Intel", "USB Audio", "Display Audio", "SST Audio"];

    /// <summary>
    /// The short name, written as people write it: a known brand in capitals ("HISENSE") is
    /// written as the brand writes it ("Hisense"), as Settings and setup show the same TV. Any
    /// other capitals stay: they are acronyms more often than shouting ("SPDIF", "AVR", "USB").
    /// </summary>
    public static string Short(string name) => Tidy(ShortPart(name));

    /// <summary>Brands that Windows and TVs name in capitals, as the brands write themselves.</summary>
    private static readonly Dictionary<string, string> Brands = new(StringComparer.Ordinal)
    {
        ["HISENSE"] = "Hisense", ["SAMSUNG"] = "Samsung", ["SONY"] = "Sony", ["PHILIPS"] = "Philips",
        ["PANASONIC"] = "Panasonic", ["TOSHIBA"] = "Toshiba", ["SHARP"] = "Sharp", ["VIZIO"] = "Vizio",
        ["DENON"] = "Denon", ["YAMAHA"] = "Yamaha", ["ONKYO"] = "Onkyo", ["MARANTZ"] = "Marantz",
        ["PIONEER"] = "Pioneer", ["SONOS"] = "Sonos", ["BOSE"] = "Bose", ["LOGITECH"] = "Logitech",
        ["RAZER"] = "Razer", ["CORSAIR"] = "Corsair", ["STEELSERIES"] = "SteelSeries", ["HYPERX"] = "HyperX",
        ["XBOX"] = "Xbox", ["SENNHEISER"] = "Sennheiser", ["ULTRAGEAR"] = "UltraGear",
    };

    private static string Tidy(string name) => string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
    {
        int start = 0, end = w.Length;
        while (start < end && !char.IsLetterOrDigit(w[start])) start++;
        while (end > start && !char.IsLetterOrDigit(w[end - 1])) end--;
        return Brands.TryGetValue(w[start..end], out var cased) ? w[..start] + cased + w[end..] : w;
    }));

    private static string ShortPart(string name)
    {
        var m = Parts().Match(name.Trim());
        if (!m.Success) return name.Trim();
        string endpoint = m.Groups[1].Value.Trim(), adapter = Numbered().Replace(m.Groups[2].Value.Trim(), "");
        if (endpoint.Length == 0) return adapter.Length > 0 ? adapter : name.Trim();
        if (adapter.Length == 0 || SoundChips.Any(c => adapter.Contains(c, StringComparison.OrdinalIgnoreCase))) return endpoint;
        return adapter;
    }

    /// <summary>Short names for a list; any that come out the same keep their full names, so every row differs.</summary>
    public static IReadOnlyList<string> ForList(IReadOnlyList<AudioDevice> devices)
    {
        var shorts = devices.Select(d => Short(d.Name)).ToList();
        return [.. shorts.Select((s, i) => shorts.Count(o => string.Equals(o, s, StringComparison.OrdinalIgnoreCase)) > 1 ? devices[i].Name : s)];
    }

    [GeneratedRegex(@"^(.*?)\s*\((.*)\)$")]
    private static partial Regex Parts();

    /// <summary>Windows' "2- " in front of a second device of the same kind.</summary>
    [GeneratedRegex(@"^\d+-\s*")]
    private static partial Regex Numbered();
}

namespace Couch.Core.Session;

/// <summary>
/// The text Windows keeps its graphics switches in (HKCU\Software\Microsoft\DirectX\
/// UserGpuPreferences, DirectXUserGlobalSettings), such as "AutoHDREnable=1;SwapEffectUpgradeEnable=1;".
/// Pure text rules, so the Windows side only reads and writes the one value: every other switch is
/// kept as it was, in its place.
/// </summary>
public static class DirectXGlobalSettings
{
    public const string AutoHdr = "AutoHDREnable";

    /// <summary>The switch's value, or null when the text has no such switch.</summary>
    public static string? Get(string? text, string name)
    {
        foreach (var (key, value) in Parts(text))
            if (value is not null && string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) return value;
        return null;
    }

    /// <summary>
    /// The text with the switch set to <paramref name="value"/> (in its place when it was there,
    /// else at the end), or taken out when <paramref name="value"/> is null. Every other switch
    /// stays as it was.
    /// </summary>
    public static string With(string? text, string name, string? value)
    {
        var parts = Parts(text).ToList();
        int at = parts.FindIndex(p => p.Value is not null && string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase));
        if (value is null)
        {
            if (at >= 0) parts.RemoveAt(at);
        }
        else if (at >= 0) parts[at] = new(parts[at].Key, value);
        else parts.Add(new(name, value));
        return string.Concat(parts.Select(p => (p.Value is null ? p.Key : p.Key + "=" + p.Value) + ";"));
    }

    /// <summary>Each part as name and value; a part without "=" is kept whole as a name with no value.</summary>
    private static IEnumerable<KeyValuePair<string, string?>> Parts(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            yield return eq <= 0 ? new(part, null) : new(part[..eq], part[(eq + 1)..]);
        }
    }
}

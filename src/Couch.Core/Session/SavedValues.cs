using System.Globalization;

namespace Couch.Core.Session;

/// <summary>
/// What a quiet-couch port read before it changed anything, as one line kept in CouchState:
/// "Name=1;Other=absent". A value that was not there is "absent", so putting it back removes it
/// again rather than leaving a value Windows never had. Numbers only (the registry DWORDs).
/// </summary>
public static class SavedValues
{
    public const string Absent = "absent";

    public static string Encode(IEnumerable<KeyValuePair<string, int?>> values) =>
        string.Join(";", values.Select(v =>
        {
            if (v.Key.Length == 0 || v.Key.Contains('=') || v.Key.Contains(';')) throw new ArgumentException($"'{v.Key}' cannot be saved as a name");
            return v.Key + "=" + (v.Value is { } n ? n.ToString(CultureInfo.InvariantCulture) : Absent);
        }));

    /// <summary>The names and values, in order. A part that cannot be read is skipped (an older or damaged state file).</summary>
    public static IReadOnlyList<KeyValuePair<string, int?>> Decode(string? text)
    {
        var list = new List<KeyValuePair<string, int?>>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string name = part[..eq], value = part[(eq + 1)..];
            if (string.Equals(value, Absent, StringComparison.OrdinalIgnoreCase)) list.Add(new(name, null));
            else if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) list.Add(new(name, n));
        }
        return list;
    }

    /// <summary>For the log and the recovery plan: "Name 1, Other not set".</summary>
    public static string Describe(string? text)
    {
        var values = Decode(text);
        return values.Count == 0 ? "nothing" : string.Join(", ", values.Select(v => v.Key + " " + (v.Value is { } n ? n.ToString(CultureInfo.InvariantCulture) : "not set")));
    }
}

/// <summary>
/// The active hours couch mode asks for: from the hour now for UpdateHoldHours (Windows allows at
/// most 18, counted from the start). Nothing changes when the person's own hours, set by hand,
/// already cover that whole time.
/// </summary>
public static class UpdateHoldRule
{
    public const int MaxHours = 18;

    /// <summary>The hours to set, or null when the current ones already cover now and the hours after it.</summary>
    public static (int Start, int End)? Plan(ActiveHours now, int hours)
    {
        hours = Math.Clamp(hours, 1, MaxHours);
        int start = Mod(now.LocalHour), end = Mod(now.LocalHour + hours);
        if (!now.Automatic && now.Start is { } s && now.End is { } e && Covers(s, e, start, hours)) return null;
        return (start, end);
    }

    /// <summary>Do active hours from <paramref name="start"/> to <paramref name="end"/> (end not included, past midnight allowed) hold every hour from <paramref name="from"/> for <paramref name="hours"/>?</summary>
    public static bool Covers(int start, int end, int from, int hours)
    {
        start = Mod(start); end = Mod(end);
        if (start == end) return false;
        int length = Mod(end - start);
        int offset = Mod(from - start);
        return offset + hours <= length;
    }

    private static int Mod(int h) => ((h % 24) + 24) % 24;
}

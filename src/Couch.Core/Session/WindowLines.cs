using System.Globalization;

namespace Couch.Core.Session;

/// <summary>
/// One desk window as windows.txt stores it: "handle|state|left|top|right|bottom", the
/// prototype's format (SaveWindows). State is the window's showCmd when it was saved. A snapped
/// window adds four more: where it really stood. Windows gives its place before the snap as the
/// normal one, and put back from that alone it came back unsnapped.
/// </summary>
public readonly record struct WindowLine(long Handle, uint State, int Left, int Top, int Right, int Bottom)
{
    /// <summary>Where a snapped window stood (left, top, right, bottom), or null for any other.</summary>
    public (int Left, int Top, int Right, int Bottom)? Snapped { get; init; }

    public override string ToString() =>
        string.Join('|', Handle, State, Left, Top, Right, Bottom) + (Snapped is { } s ? $"|{s.Left}|{s.Top}|{s.Right}|{s.Bottom}" : "");

    public static bool TryParse(string line, out WindowLine w)
    {
        w = default;
        var p = line.Split('|');
        if (p.Length is not (6 or 10)) return false;
        var c = CultureInfo.InvariantCulture;
        if (!long.TryParse(p[0], NumberStyles.Integer, c, out long h) ||
            !uint.TryParse(p[1], NumberStyles.Integer, c, out uint s) ||
            !int.TryParse(p[2], NumberStyles.Integer, c, out int l) ||
            !int.TryParse(p[3], NumberStyles.Integer, c, out int t) ||
            !int.TryParse(p[4], NumberStyles.Integer, c, out int r) ||
            !int.TryParse(p[5], NumberStyles.Integer, c, out int b)) return false;
        (int, int, int, int)? snapped = null;
        if (p.Length == 10)
        {
            if (!int.TryParse(p[6], NumberStyles.Integer, c, out int sl) ||
                !int.TryParse(p[7], NumberStyles.Integer, c, out int st) ||
                !int.TryParse(p[8], NumberStyles.Integer, c, out int sr) ||
                !int.TryParse(p[9], NumberStyles.Integer, c, out int sb)) return false;
            snapped = (sl, st, sr, sb);
        }
        w = new WindowLine(h, s, l, t, r, b) { Snapped = snapped };
        return true;
    }

    /// <summary>
    /// How to show it again without stealing focus where possible: minimized stays minimized
    /// (SW_SHOWMINNOACTIVE), maximized stays maximized (SW_MAXIMIZE), anything else normal
    /// without activating (SW_SHOWNOACTIVATE).
    /// </summary>
    public uint RestoreShowCommand => State == 2 ? 7u : State == 3 ? 3u : 4u;

    /// <summary>Restore order: back-most first, so the stacking order ends up as it was.</summary>
    public static IEnumerable<WindowLine> InRestoreOrder(IEnumerable<string> lines)
    {
        var parsed = new List<WindowLine>();
        foreach (var l in lines) if (TryParse(l, out var w)) parsed.Add(w);
        parsed.Reverse();
        return parsed;
    }

    /// <summary>Minimized, maximized or normal, whatever showCmd said it with.</summary>
    private static int Kind(uint state) => state is 2 or 6 or 7 ? 2 : state == 3 ? 3 : 1;

    /// <summary>The line in <paramref name="now"/> for the same window as <paramref name="saved"/>, or null.</summary>
    public static string? Current(string saved, IEnumerable<string> now)
    {
        if (!TryParse(saved, out var s)) return null;
        foreach (var l in now) if (TryParse(l, out var w) && w.Handle == s.Handle) return l;
        return null;
    }

    /// <summary>
    /// The saved windows that are still there but no longer as saved (another rectangle, or
    /// minimized, maximized or normal where they were not): those to put back again.
    /// </summary>
    public static IReadOnlyList<string> Moved(IEnumerable<string> saved, IEnumerable<string> now)
    {
        var current = new Dictionary<long, WindowLine>();
        foreach (var l in now) if (TryParse(l, out var w)) current[w.Handle] = w;
        var moved = new List<string>();
        foreach (var l in saved)
        {
            if (!TryParse(l, out var w) || !current.TryGetValue(w.Handle, out var c)) continue;
            // A snapped window is where it was when its real place is, snapped still or only put there.
            bool there = w.Snapped is { } place
                ? (c.Snapped ?? (c.Left, c.Top, c.Right, c.Bottom)) == place
                : c.Snapped is null && (c.Left, c.Top, c.Right, c.Bottom) == (w.Left, w.Top, w.Right, w.Bottom);
            if (Kind(c.State) != Kind(w.State) || !there) moved.Add(l);
        }
        return moved;
    }
}

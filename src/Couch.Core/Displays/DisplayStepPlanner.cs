namespace Couch.Core.Displays;

/// <summary>
/// One way Windows can connect a picture (a source) to a screen (a target), as Windows' display
/// settings list them: every source can feed every screen its graphics card can reach, and the
/// active ones make up the desktop. Size, place and rate are filled in for active ones only.
/// </summary>
/// <param name="Index">Its place in Windows' list, so the platform side can find it again.</param>
/// <param name="Adapter">The graphics card (its LUID).</param>
/// <param name="Available">A screen is plugged in and on at the other end.</param>
/// <param name="ShortId">The screen's short monitor ID (GSM5CE9), '' when none is plugged in.</param>
/// <param name="DevicePath">Windows' path for the screen, '' when none is plugged in.</param>
/// <param name="SourceName">The output name (\\.\DISPLAY1).</param>
/// <param name="Orientation">0 landscape, 1 portrait, 2 landscape flipped, 3 portrait flipped.</param>
public sealed record DisplayPath(
    int Index, long Adapter, uint SourceId, uint TargetId,
    bool Active, bool Available,
    string ShortId, string DevicePath, string SourceName,
    int X = 0, int Y = 0, int Width = 0, int Height = 0, int Frequency = 0, int Orientation = 0)
{
    /// <summary>Its rate is the broadcast kind just under the whole number (59.94 for 60: <see cref="DisplayRate"/>); null when not known.</summary>
    public bool? Ntsc { get; init; }

    public (long, uint) Source => (Adapter, SourceId);
    public (long, uint) Target => (Adapter, TargetId);
}

/// <summary>Where a screen should go. Width, Height and Frequency 0 keep what it has; Orientation -1 keeps its turn.</summary>
public sealed record Placement(int X, int Y, int Width = 0, int Height = 0, int Frequency = 0, int Orientation = -1)
{
    /// <summary>See <see cref="DisplayPath.Ntsc"/>; null keeps to the whole number alone (layouts saved before it was kept).</summary>
    public bool? Ntsc { get; init; }
}

/// <summary>
/// Layouts hold a screen's rate as a whole number, where 59.94 Hz and 60 Hz are both 60: a desk
/// screen at 59.94 came back at 60. Which of the two it was is kept beside the number.
/// </summary>
public static class DisplayRate
{
    /// <summary>The rate is a whole number times 1000/1001 (23.976, 59.94, 119.88), not just any rate near one (59.951).</summary>
    public static bool IsNtsc(uint numerator, uint denominator)
    {
        if (numerator == 0 || denominator == 0) return false;
        double times = (double)numerator / denominator * 1.001;
        return Math.Abs(times - Math.Round(times)) < 0.005;
    }

    /// <summary>The rate to ask Windows for, as a fraction.</summary>
    public static (uint Numerator, uint Denominator) Fraction(int hz, bool? ntsc) =>
        ntsc == true ? ((uint)hz * 1000, 1001u) : ((uint)hz, 1u);
}

/// <summary>A path to make active. No placement: Windows picks size, rate and place, as it does for Win+P.</summary>
public sealed record WantedPath(int Index, Placement? Place);

/// <summary>What to apply, or null with the reason nothing is applied.</summary>
public sealed record DisplayStepPlan(IReadOnlyList<WantedPath>? Paths, string Note)
{
    public static DisplayStepPlan Nothing(string why) => new(null, why);
}

/// <summary>A command in MultiMonitorTool's words: /enable GSM5CE9, /SaveConfig "C:\x.cfg".</summary>
public sealed record DisplayStepCommand(string Verb, IReadOnlyList<string> Args)
{
    /// <summary>Splits on spaces, keeping "quoted parts" whole. Null when there is no /verb.</summary>
    public static DisplayStepCommand? Parse(string arguments)
    {
        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in arguments)
        {
            if (c == '"') { quoted = !quoted; any = true; continue; }
            if (c == ' ' && !quoted)
            {
                if (any) words.Add(current.ToString());
                current.Clear(); any = false;
                continue;
            }
            current.Append(c); any = true;
        }
        if (any) words.Add(current.ToString());
        if (words.Count == 0 || !words[0].StartsWith('/') || words[0].Length < 2) return null;
        return new DisplayStepCommand(words[0][1..].ToLowerInvariant(), words.Skip(1).ToList());
    }
}

/// <summary>
/// Works out MultiMonitorTool's steps on Windows' own list of display paths, so that
/// WindowsDisplaySteps only has to read the list and apply the result. Never plans a desktop
/// with no screen on: such a step is refused and the screens stay as they are.
/// </summary>
public static class DisplayStepPlanner
{
    /// <summary>An ID matches a screen by its short monitor ID; an output name (\\.\DISPLAY3) only an active one.</summary>
    public static bool Matches(DisplayPath p, string id) =>
        id.StartsWith(@"\\.\", StringComparison.Ordinal)
            ? p.Active && Same(p.SourceName, id)
            : p.ShortId.Length > 0 && Same(p.ShortId, id);

    /// <summary>/enable: switches these screens on as well; Windows places them as it remembers them.</summary>
    public static DisplayStepPlan Enable(IReadOnlyList<DisplayPath> paths, IReadOnlyList<string> ids)
    {
        var active = paths.Where(p => p.Active).ToList();
        var wanted = active.Select(Keep).ToList();
        var sources = active.Select(p => p.Source).ToHashSet();
        var targets = active.Select(p => p.Target).ToHashSet();
        var notes = new List<string>();
        bool changed = false;
        foreach (var id in ids)
        {
            if (active.Any(p => Matches(p, id))) { notes.Add($"{id} is already on"); continue; }
            var pick = paths
                .Where(p => !p.Active && p.Available && Matches(p, id) && !sources.Contains(p.Source) && !targets.Contains(p.Target))
                .OrderBy(p => p.SourceId)
                .FirstOrDefault();
            if (pick is null) { notes.Add($"{id} is not connected"); continue; }
            wanted.Add(new WantedPath(pick.Index, null));
            sources.Add(pick.Source);
            targets.Add(pick.Target);
            notes.Add($"{id} on {OutputOf(paths, pick)}");
            changed = true;
        }
        return changed ? new(wanted, string.Join("; ", notes)) : DisplayStepPlan.Nothing(string.Join("; ", notes));
    }

    /// <summary>/disable: switches these screens off. Refused if it would leave no screen on.</summary>
    public static DisplayStepPlan Disable(IReadOnlyList<DisplayPath> paths, IReadOnlyList<string> ids)
    {
        var active = paths.Where(p => p.Active).ToList();
        var keep = active.Where(p => !ids.Any(id => Matches(p, id))).ToList();
        if (keep.Count == active.Count) return DisplayStepPlan.Nothing("none of them is on");
        if (keep.Count == 0) return DisplayStepPlan.Nothing("refused: that would switch every screen off");
        var off = active.Except(keep).Select(p => p.ShortId);
        return new(WithMainAtOrigin(keep.Select(Keep).ToList(), paths), "off: " + string.Join(", ", off));
    }

    /// <summary>/SetPrimary: makes this screen the main one by moving the desktop so it sits at 0,0.</summary>
    public static DisplayStepPlan SetPrimary(IReadOnlyList<DisplayPath> paths, string id)
    {
        var active = paths.Where(p => p.Active).ToList();
        var main = active.FirstOrDefault(p => Matches(p, id));
        if (main is null) return DisplayStepPlan.Nothing($"{id} is not on");
        if (main.X == 0 && main.Y == 0) return DisplayStepPlan.Nothing($"{id} is already the main screen");
        int dx = main.X, dy = main.Y;
        return new(active.Select(p => new WantedPath(p.Index, new Placement(p.X - dx, p.Y - dy))).ToList(), $"{id} is the main screen");
    }

    /// <summary>/SaveConfig: every screen that is on, then every other plugged-in screen as off.</summary>
    public static IReadOnlyList<LayoutMonitor> Save(IReadOnlyList<DisplayPath> paths)
    {
        var list = new List<LayoutMonitor>();
        var seen = new HashSet<(long, uint)>();
        foreach (var p in paths.Where(p => p.Active))
        {
            if (!seen.Add(p.Target)) continue;
            list.Add(new LayoutMonitor(p.SourceName, p.ShortId, p.DevicePath, p.Width, p.Height, p.Frequency, p.Orientation, p.X, p.Y) { Ntsc = p.Ntsc });
        }
        foreach (var p in paths.Where(p => !p.Active && p.Available && p.ShortId.Length > 0))
        {
            if (!seen.Add(p.Target)) continue;
            list.Add(new LayoutMonitor("", p.ShortId, p.DevicePath, 0, 0, 0, 0, 0, 0));
        }
        return list;
    }

    /// <summary>
    /// /LoadConfig: exactly the saved screens on, in their saved places, sizes, rates and turns;
    /// every other screen off. A saved screen that is not plugged in is left out (noted). Refused
    /// if none of the saved screens is there.
    /// </summary>
    public static DisplayStepPlan Load(IReadOnlyList<DisplayPath> paths, IReadOnlyList<LayoutMonitor> layout)
    {
        var on = layout.Where(m => m.On).ToList();
        if (on.Count == 0) return DisplayStepPlan.Nothing("refused: the saved layout has no screen on");
        var chosen = new Dictionary<LayoutMonitor, DisplayPath>();
        var sources = new HashSet<(long, uint)>();
        var targets = new HashSet<(long, uint)>();

        // Screens that are on already keep their own connection, so nothing else takes it.
        foreach (var m in on)
        {
            var p = paths.FirstOrDefault(p => p.Active && Is(p, m) && !targets.Contains(p.Target));
            if (p is null) continue;
            chosen[m] = p;
            sources.Add(p.Source);
            targets.Add(p.Target);
        }
        var notes = new List<string>();
        foreach (var m in on.Where(m => !chosen.ContainsKey(m)))
        {
            var p = paths
                .Where(p => !p.Active && p.Available && Is(p, m) && !sources.Contains(p.Source) && !targets.Contains(p.Target))
                .OrderByDescending(p => Same(p.SourceName, m.Name))
                .ThenBy(p => p.SourceId)
                .FirstOrDefault();
            if (p is null) continue;
            chosen[m] = p;
            sources.Add(p.Source);
            targets.Add(p.Target);
        }
        // Windows' path for a screen names the plug it is in: one moved to another is found by its ID.
        foreach (var m in on.Where(m => !chosen.ContainsKey(m) && m.ShortId.Length > 0).ToList())
        {
            var p = paths
                .Where(p => (p.Active || p.Available) && Same(p.ShortId, m.ShortId) && !sources.Contains(p.Source) && !targets.Contains(p.Target))
                .OrderByDescending(p => p.Active).ThenByDescending(p => Same(p.SourceName, m.Name)).ThenBy(p => p.SourceId)
                .FirstOrDefault();
            if (p is null) { notes.Add($"{Label(m)} is not connected; left out"); continue; }
            notes.Add($"{Label(m)} is in another plug than when the layout was saved");
            chosen[m] = p;
            sources.Add(p.Source);
            targets.Add(p.Target);
        }
        foreach (var m in on.Where(m => !chosen.ContainsKey(m) && m.ShortId.Length == 0)) notes.Add($"{Label(m)} is not connected; left out");
        if (chosen.Count == 0) return DisplayStepPlan.Nothing("refused: none of the saved screens is connected");

        var wanted = on.Where(chosen.ContainsKey)
            .Select(m => new WantedPath(chosen[m].Index, new Placement(m.X, m.Y, m.Width, m.Height, m.Frequency, m.Orientation) { Ntsc = m.Ntsc }))
            .ToList();
        wanted = WithMainAtOrigin(wanted, paths);

        var activeNow = paths.Where(p => p.Active).Select(p => p.Index).ToHashSet();
        bool same = activeNow.SetEquals(wanted.Select(w => w.Index)) && wanted.All(w => AsIs(paths[IndexOf(paths, w.Index)], w.Place!));
        if (same) return DisplayStepPlan.Nothing("the screens are already as saved");
        notes.Insert(0, "on: " + string.Join(", ", on.Where(chosen.ContainsKey).Select(Label)));
        return new(wanted, string.Join("; ", notes));
    }

    /// <summary>The plan as one log line per screen.</summary>
    public static string Describe(IReadOnlyList<DisplayPath> paths, IReadOnlyList<WantedPath> wanted) =>
        string.Join("  ;  ", wanted.Select(w =>
        {
            var p = paths[IndexOf(paths, w.Index)];
            string id = p.ShortId.Length > 0 ? p.ShortId : $"target {p.TargetId}";
            if (w.Place is not { } pl) return $"{id} on source {p.SourceId} (Windows places it)";
            string size = pl.Width > 0 ? $" {pl.Width}x{pl.Height}" : "";
            string rate = pl.Frequency > 0 ? $" {pl.Frequency}{(pl.Ntsc == true ? "/1.001" : "")} Hz" : "";
            string turn = pl.Orientation > 0 ? $" turned {pl.Orientation}" : "";
            return $"{id} at {pl.X},{pl.Y}{size}{rate}{turn}";
        }));

    // ---- helpers ----

    private static WantedPath Keep(DisplayPath p) => new(p.Index, new Placement(p.X, p.Y));

    private static bool AsIs(DisplayPath p, Placement pl) =>
        p.Active && p.X == pl.X && p.Y == pl.Y
        && (pl.Width == 0 || (pl.Width == p.Width && pl.Height == p.Height))
        && SameRate(p, pl)
        && (pl.Orientation < 0 || pl.Orientation == p.Orientation);

    /// <summary>The rate asked is the one it has; 59.94 and 60 differ when both are known.</summary>
    public static bool SameRate(DisplayPath p, Placement pl) =>
        pl.Frequency == 0 || (pl.Frequency == p.Frequency && (pl.Ntsc is not { } n || p.Ntsc is not { } is_ || n == is_));

    /// <summary>
    /// Windows needs one screen at 0,0 (the main one). If none of the placed screens is there,
    /// the whole desktop moves so the first one is.
    /// </summary>
    private static List<WantedPath> WithMainAtOrigin(List<WantedPath> wanted, IReadOnlyList<DisplayPath> paths)
    {
        var placed = wanted.Where(w => w.Place is not null).ToList();
        if (placed.Count == 0 || placed.Any(w => w.Place!.X == 0 && w.Place.Y == 0)) return wanted;
        int dx = placed[0].Place!.X, dy = placed[0].Place!.Y;
        return wanted.Select(w => w.Place is { } pl ? w with { Place = pl with { X = pl.X - dx, Y = pl.Y - dy } } : w).ToList();
    }

    private static bool Is(DisplayPath p, LayoutMonitor m) =>
        m.DevicePath.Length > 0 && p.DevicePath.Length > 0
            ? Same(p.DevicePath, m.DevicePath)
            : m.ShortId.Length > 0 && Same(p.ShortId, m.ShortId);

    private static string Label(LayoutMonitor m) => m.ShortId.Length > 0 ? m.ShortId : m.Name;

    private static string OutputOf(IReadOnlyList<DisplayPath> paths, DisplayPath p) =>
        p.SourceName.Length > 0 ? p.SourceName : $"source {p.SourceId}";

    private static int IndexOf(IReadOnlyList<DisplayPath> paths, int index)
    {
        for (int i = 0; i < paths.Count; i++) if (paths[i].Index == index) return i;
        throw new ArgumentException($"no path {index}");
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

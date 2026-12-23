using System.Text.Json;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Session;
using Serilog;

namespace Couch.Core.Desktop;

/// <summary>One icon on the desktop: Windows' own name for what it stands for, and where it is.</summary>
public sealed record DesktopIcon(string Id, int X, int Y);

/// <summary>The desktop's icons now. Arranged: Windows places them by itself (Auto arrange), so there is nothing to put back.</summary>
public sealed record DesktopIconsReading(bool Arranged, IReadOnlyList<DesktopIcon> Icons);

/// <summary>The icons on the desktop (Explorer's own view of it).</summary>
public interface IDesktopIcons
{
    DesktopIconsReading Read();

    /// <summary>Moves these icons to these places; the ones no longer there are left out. Returns how many it moved.</summary>
    int Place(IReadOnlyList<DesktopIcon> icons);
}

/// <summary>No desktop to read: tests, and runs that wire none.</summary>
public sealed class NoDesktopIcons : IDesktopIcons
{
    public static readonly NoDesktopIcons Instance = new();
    public DesktopIconsReading Read() => new(true, []);
    public int Place(IReadOnlyList<DesktopIcon> icons) => 0;
}

/// <summary>
/// Remembers where the desktop's icons are and puts them back (RestoreIconsAndPointer). Windows
/// moves the icons of a screen that goes away onto the one that stays, and does not always move
/// them back. Explorer goes on shuffling for a moment after the screens return, so they are read
/// again after each go, up to <see cref="Tries"/> times. An icon that is gone is not made again,
/// and one that is new stays where it is.
/// </summary>
public sealed class IconKeeper(IDesktopIcons icons, IFileSystem files, string path, ILogger log)
{
    public const int Tries = 4;

    /// <summary>How long Explorer gets between two looks.</summary>
    public const int SettleMs = 700;

    public bool Saved => files.FileExists(path);

    /// <summary>Saves the icons' places. False, and nothing saved, when Windows arranges them itself or there are none.</summary>
    public bool Remember()
    {
        Forget(); // an earlier session's places must never be put back if this reading fails
        var now = icons.Read();
        if (now.Arranged || now.Icons.Count == 0)
        {
            log.Line(now.Arranged ? "icons: Windows arranges them by itself; nothing to remember" : "icons: none on the desktop");
            return false;
        }
        files.CreateDirectory(Path.GetDirectoryName(path)!);
        files.WriteAllText(path, JsonSerializer.Serialize(now.Icons));
        log.Line($"icons: remembered where {now.Icons.Count} desktop icons are");
        return true;
    }

    public void Forget()
    {
        if (files.FileExists(path)) files.Delete(path);
    }

    /// <summary>The saved icons that stand somewhere else now.</summary>
    public static IReadOnlyList<DesktopIcon> Moved(IReadOnlyList<DesktopIcon> saved, IReadOnlyList<DesktopIcon> now)
    {
        var at = new Dictionary<string, DesktopIcon>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in now) at[i.Id] = i;
        return [.. saved.Where(s => at.TryGetValue(s.Id, out var n) && (n.X != s.X || n.Y != s.Y))];
    }

    /// <param name="settle">Waits this many milliseconds; false when there is no time to (couch mode is asked for again).</param>
    public void PutBack(Func<int, bool> settle)
    {
        if (!Saved) return;
        var saved = JsonSerializer.Deserialize<List<DesktopIcon>>(files.ReadAllText(path)) ?? [];
        int left = 0;
        for (int i = 0; i < Tries; i++)
        {
            var now = icons.Read();
            if (now.Arranged) { log.Line("icons: Windows arranges them by itself now; left alone"); return; }
            var moved = Moved(saved, now.Icons);
            left = moved.Count;
            if (left == 0)
            {
                log.Line(i == 0 ? $"icons: all {saved.Count} where they were" : "icons: after: all where they were");
                return;
            }
            log.Line($"icons: before: {left} of {saved.Count} moved; put back {icons.Place(moved)}");
            if (!settle(SettleMs)) return;
        }
        left = Moved(saved, icons.Read().Icons).Count;
        log.Line(left == 0 ? "icons: after: all where they were" : $"icons: after: {left} still not where they were; left alone");
    }
}

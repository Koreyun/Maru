using Couch.Core.Settings;

namespace Couch.Core.Browse;

/// <summary>Why the library is looked through again.</summary>
public enum RefreshReason
{
    /// <summary>The shell started (after the saved library is on screen).</summary>
    Start,
    /// <summary>The shell came to the front: a new couch session, or back from the desk.</summary>
    Front,
    /// <summary>A watched folder changed (Steam's library files, a game folder, a media folder).</summary>
    Folders,
    /// <summary>Nothing else looked for a long time.</summary>
    Backstop,
    /// <summary>Network shares, which are not watched (setting WatchSharesByTimer), are looked at on their own timer.</summary>
    Shares,
}

/// <summary>
/// The times <see cref="RefreshRule"/> works to. Defaults keep an idle PC idle: one look an hour
/// at most when nothing happens, a few seconds' wait after a folder changes, and never two looks
/// for changes closer than <see cref="FolderGap"/>.
/// </summary>
public sealed record RefreshTimings
{
    /// <summary>AutoRefreshLibrary: look on start, on coming to the front and by the backstop.</summary>
    public bool Automatic { get; init; } = true;

    /// <summary>WatchLibraryFolders: look after a watched folder changes.</summary>
    public bool WatchFolders { get; init; } = true;

    /// <summary>Coming to the front looks only when the last look started at least this long ago (LibraryRefreshGapMinutes).</summary>
    public TimeSpan FrontGap { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>After a folder changes, wait until it has been quiet this long (a copy in progress is looked at once).</summary>
    public TimeSpan Debounce { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>Folders that never go quiet (a download writing its manifest) are still looked at after this long.</summary>
    public TimeSpan MaxWait { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>A look for folder changes starts at least this long after the last look ended.</summary>
    public TimeSpan FolderGap { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Look again after this long without any other look (LibraryRefreshMinutes); null: never.</summary>
    public TimeSpan? Backstop { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>While a game or film plays, a look that is due is held and checked again this often.</summary>
    public TimeSpan PlayingRecheck { get; init; } = TimeSpan.FromMinutes(1);

    public static RefreshTimings From(CouchSettings s) => new()
    {
        Automatic = s.AutoRefreshLibrary,
        WatchFolders = s.WatchLibraryFolders,
        FrontGap = TimeSpan.FromMinutes(Math.Max(0, s.LibraryRefreshGapMinutes)),
        Backstop = s.LibraryRefreshMinutes > 0 ? TimeSpan.FromMinutes(s.LibraryRefreshMinutes) : null,
    };

    public override string ToString() =>
        $"automatic {(Automatic ? "on" : "off")} (AutoRefreshLibrary), folders watched {(WatchFolders ? "yes" : "no")} (WatchLibraryFolders), " +
        $"on coming to the front at most every {FrontGap.TotalMinutes:0} min, after a folder change {Debounce.TotalSeconds:0} s quiet " +
        $"(at most {MaxWait.TotalSeconds:0} s, {FolderGap.TotalSeconds:0} s after the last look), backstop {(Backstop is { } b ? $"{b.TotalMinutes:0} min" : "off")}";
}

/// <summary>
/// When one library (the games, or the films and shows) is looked through again, so it keeps
/// itself up to date without anyone choosing Refresh library:
/// on start; on coming to the front, at most once per <see cref="RefreshTimings.FrontGap"/>; after
/// a watched folder changes, once it has been quiet for <see cref="RefreshTimings.Debounce"/> (and
/// at most <see cref="RefreshTimings.MaxWait"/> after the first change); and by the backstop.
/// Never while a game or film plays: a look that falls due then waits until play ends. One look at
/// a time; a change seen during a look is looked at after it. Pure: the caller passes the time
/// (a monotonic clock) and owns the timer, so it is tested with a fake clock.
/// </summary>
public sealed class RefreshRule(RefreshTimings timings)
{
    private TimeSpan? _lastStarted;
    private TimeSpan? _lastFinished;
    private TimeSpan? _created;
    private TimeSpan? _firstChange;
    private TimeSpan? _lastChange;
    private RefreshReason? _asked; // Start or Front, due at once

    public RefreshTimings Timings { get; } = timings;

    /// <summary>
    /// Look at least this often (network shares, which are not watched: setting
    /// WatchSharesByTimer, every ShareLookMinutes), counted from the last look; null: no such timer.
    /// Like folder changes, it needs WatchFolders on.
    /// </summary>
    public TimeSpan? PollEvery { get; set; }

    /// <summary>A look is running now (between <see cref="Take"/> and <see cref="Finished"/>).</summary>
    public bool Running { get; private set; }

    /// <summary>The shell started. True when a look is now asked for.</summary>
    public bool Started(TimeSpan now)
    {
        _created ??= now;
        // The window's first activation can come before the start: one look covers both.
        if (!Timings.Automatic || Running || _lastStarted is not null) return false;
        _asked = RefreshReason.Start;
        return true;
    }

    /// <summary>
    /// The shell came to the front. True when a look is now asked for; false when it is off or
    /// the last look started less than <see cref="RefreshTimings.FrontGap"/> ago (throttled).
    /// </summary>
    public bool CameForward(TimeSpan now)
    {
        _created ??= now;
        if (!Timings.Automatic) return false;
        if (_asked is not null) return true;
        if (Running || (_lastStarted is { } last && now - last < Timings.FrontGap)) return false;
        _asked = RefreshReason.Front;
        return true;
    }

    /// <summary>A watched folder changed. Ignored when folder watching is off.</summary>
    public void FolderChanged(TimeSpan now)
    {
        _created ??= now;
        if (!Timings.WatchFolders) return;
        _firstChange ??= now;
        _lastChange = now;
    }

    /// <summary>Changes are waiting for a look.</summary>
    public bool ChangesWaiting => _firstChange is not null;

    /// <summary>
    /// What is due at <paramref name="now"/> and why, or null: nothing, a look is running, or it
    /// is held because something plays.
    /// </summary>
    public RefreshReason? Due(TimeSpan now, bool playing)
    {
        if (Running || playing) return null;
        if (_asked is { } asked) return asked;
        if (FoldersDueAt() is { } folders && now >= folders) return RefreshReason.Folders;
        if (PollDueAt() is { } poll && now >= poll && (BackstopDueAt() is not { } b || poll < b)) return RefreshReason.Shares;
        if (BackstopDueAt() is { } backstop && now >= backstop) return RefreshReason.Backstop;
        return null;
    }

    /// <summary>
    /// Takes what is due (see <see cref="Due"/>) and marks the look as running; the caller starts
    /// it and calls <see cref="Finished"/> when it ends. Null when nothing is due.
    /// </summary>
    public RefreshReason? Take(TimeSpan now, bool playing)
    {
        var due = Due(now, playing);
        if (due is null) return null;
        Running = true;
        _lastStarted = now;
        _asked = null;
        // Every change seen so far is covered by this look; later ones wait for the next.
        _firstChange = null;
        _lastChange = null;
        return due;
    }

    /// <summary>The look ended (done, failed or cancelled).</summary>
    public void Finished(TimeSpan now)
    {
        Running = false;
        _lastFinished = now;
    }

    /// <summary>
    /// When the caller should ask <see cref="Due"/> again: the earliest moment something falls due,
    /// <see cref="RefreshTimings.PlayingRecheck"/> from now while play holds a due look, or null
    /// when nothing is waiting (no backstop, and no change seen) or a look is running.
    /// </summary>
    public TimeSpan? NextCheck(TimeSpan now, bool playing)
    {
        if (Running) return null;
        TimeSpan? next = _asked is not null ? now : null;
        next = Earliest(next, FoldersDueAt());
        next = Earliest(next, BackstopDueAt());
        next = Earliest(next, PollDueAt());
        if (next is not { } at) return null;
        if (playing && at <= now) return now + Timings.PlayingRecheck;
        return at < now ? now : at;
    }

    private TimeSpan? FoldersDueAt()
    {
        if (_firstChange is not { } first || _lastChange is not { } last) return null;
        var quiet = last + Timings.Debounce;
        var capped = first + Timings.MaxWait;
        var due = quiet < capped ? quiet : capped;
        if (_lastFinished is { } finished && due < finished + Timings.FolderGap) due = finished + Timings.FolderGap;
        return due;
    }

    private TimeSpan? BackstopDueAt()
    {
        if (!Timings.Automatic || Timings.Backstop is not { } backstop) return null;
        var from = _lastFinished ?? _created;
        return from is { } f ? f + backstop : null;
    }

    private TimeSpan? PollDueAt()
    {
        if (!Timings.WatchFolders || PollEvery is not { } every || every <= TimeSpan.Zero) return null;
        var from = _lastFinished ?? _created;
        return from is { } f ? f + every : null;
    }

    private static TimeSpan? Earliest(TimeSpan? a, TimeSpan? b) => a is null ? b : b is null ? a : a < b ? a : b;
}

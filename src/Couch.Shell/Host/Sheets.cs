using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Browse;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;

namespace Couch.Shell.Host;

/// <summary>One choice in a pick-one sheet (sort by, store, genre): its words, whether it is the one in use, and what choosing it does.</summary>
public sealed record SheetChoice(string Title, bool Current, Action Choose);

/// <summary>
/// The slide-in sheet (CouchSheet) opened from a page rather than from a button the frame owns:
/// the sort and filter chips, Add to collection. It finds the page's frame, keeps focus inside,
/// closes before the choice runs, and puts focus back where it was, like the Options sheet.
/// </summary>
public static class Sheets
{
    /// <summary>The most rows a sheet holds, so the longest one ends above the hint bar's band.</summary>
    public const int MaxRows = 7;

    public static NavigationFrame? FrameOf(Control from) => from as NavigationFrame ?? from.FindAncestorOfType<NavigationFrame>();

    /// <summary>The row that holds what did not fit: "More", with how many rows it opens.</summary>
    public const string More = "More";

    /// <summary>
    /// A sheet's rows, never more than <see cref="MaxRows"/>: past it, the first MaxRows - 1 stay
    /// and the rest go behind one last "More" row, which opens them in a sheet of their own
    /// (<paramref name="openRest"/>). Up to MaxRows rows come back as they are.
    /// </summary>
    public static IReadOnlyList<MenuChoice> Fold(IReadOnlyList<MenuChoice> choices, Action<IReadOnlyList<MenuChoice>> openRest)
    {
        if (choices.Count <= MaxRows) return choices;
        var rest = choices.Skip(MaxRows - 1).ToList();
        return [.. choices.Take(MaxRows - 1), new MenuChoice(More, "IconMenu", () => openRest(rest), $"{rest.Count} more")];
    }

    /// <summary>A sheet of actions (each with its icon). False when the control is not in a frame (screenshots).</summary>
    public static bool Open(Control from, string label, string title, IReadOnlyList<MenuChoice> choices, int focus = 0)
    {
        if (FrameOf(from) is not { } frame || choices.Count == 0) return false;
        var folded = Fold(choices, rest => Dispatcher.UIThread.Post(() => Open(frame, label, title, rest, Math.Max(0, focus - (MaxRows - 1)))));
        var wrapped = folded.Select(c => c with { Choose = () => { frame.CloseOverlay(sound: false); c.Choose(); } }).ToList();
        var sheet = new CouchSheet(label, title, wrapped);
        frame.OpenOverlay(sheet, sheet.Rows[Math.Clamp(focus, 0, sheet.Rows.Count - 1)], toggle: NavAction.X);
        return true;
    }

    /// <summary>
    /// A pick-one sheet: the choice in use has the check (the settings choice list's look) and has
    /// focus. More choices than a sheet holds go behind "More", which has the focus when the one
    /// in use is there.
    /// </summary>
    public static bool Pick(Control from, string label, string title, IReadOnlyList<SheetChoice> choices)
    {
        var menu = choices.Select(c => new MenuChoice(c.Title, c.Current ? "IconCheck" : "IconBlank", c.Choose)).ToList();
        int current = Math.Max(0, choices.ToList().FindIndex(c => c.Current));
        return Open(from, label, title, menu, current);
    }
}

/// <summary>
/// The shelf's debounce on screen (Core Browse/SettleRule, Motion.ShelfSettle): a single press
/// swaps the shelf at once; while the stick is held only the last focused item is shown, once
/// focus rests. One timer, restarted, never one per move. <see cref="Instant"/> (screenshots)
/// swaps every time.
/// </summary>
public sealed class ShelfSettler
{
    private readonly SettleRule _rule;
    private readonly Func<TimeSpan> _now;
    private readonly DispatcherTimer _timer;
    private Action? _pending;

    public ShelfSettler(TimeSpan? settle = null, Func<TimeSpan>? now = null)
    {
        _rule = new SettleRule(settle ?? Couch.Core.Design.DesignTokens.Motion.ShelfSettle);
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed);
        _timer = new DispatcherTimer { Interval = _rule.Settle };
        _timer.Tick += (_, _) => Flush();
    }

    public bool Instant { get; set; }

    /// <summary>A swap is waiting for focus to rest.</summary>
    public bool Pending => _pending is not null;

    /// <summary>Focus moved: <paramref name="apply"/> runs now, or replaces the swap waiting to run.</summary>
    public void Show(Action apply)
    {
        if (Instant || _rule.Moved(_now()))
        {
            _pending = null;
            _timer.Stop();
            apply();
            return;
        }
        _pending = apply;
        _timer.Stop();
        _timer.Interval = _rule.DueAt is { } due && due > _now() ? due - _now() : _rule.Settle;
        _timer.Start();
    }

    /// <summary>Something else took the shelf: the swap waiting to run is dropped.</summary>
    public void Cancel()
    {
        _pending = null;
        _timer.Stop();
    }

    /// <summary>The timer's turn (tests call it with their own clock): runs the waiting swap once it is due.</summary>
    public void Flush()
    {
        _timer.Stop();
        if (_pending is null) return;
        if (_rule.Tick(_now()))
        {
            var apply = _pending;
            _pending = null;
            apply();
            return;
        }
        if (_rule.DueAt is { } due)
        {
            _timer.Interval = due > _now() ? due - _now() : TimeSpan.FromMilliseconds(1);
            _timer.Start();
        }
    }
}

/// <summary>
/// The one remembered-views file for the whole shell (views.json), so the games grid and the
/// films and shows grids never write over each other's choices. In memory when no data folder
/// can be found (screenshots, other platforms).
/// </summary>
public static class ShellViews
{
    private static ViewMemory? _shared;

    public static ViewMemory Shared => _shared ??= Create();

    private static ViewMemory Create()
    {
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
                return new ViewMemory(new Couch.Core.IO.PhysicalFileSystem(), ViewMemory.DefaultPath(Couch.Platform.Windows.WindowsAppPaths.Create()));
        }
        catch (Exception) { }
        return ViewMemory.InMemory();
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Couch.Core.Design;

/// <summary>
/// When each step of a program's start happened, counted from the process start: the shell's
/// first frame of Home and Home taking presses, the tray's icon.
/// Each step is kept once (the first time it is reached); later marks of the same step are
/// ignored, so a page built again does not move "home built". Thread-safe; no Avalonia, no Windows.
/// </summary>
public sealed class StartupTimeline(Func<TimeSpan> sinceProcessStart)
{
    // The steps the budgets and the report name (the shell marks more, for the log).
    public const string FirstFrame = "first frame";
    public const string Interactive = "home interactive";
    public const string TrayReady = "tray ready";

    private readonly object _gate = new();
    private readonly List<(string Name, TimeSpan At)> _marks = [];
    private readonly List<(string Step, Action Action)> _waiting = [];

    /// <summary>
    /// Records <paramref name="name"/> now, unless it was recorded before; returns when it was
    /// reached. The first time, what waits for it (<see cref="WhenReached"/>) runs, on this thread.
    /// </summary>
    public TimeSpan Mark(string name)
    {
        var now = sinceProcessStart();
        List<Action> run = [];
        lock (_gate)
        {
            foreach (var m in _marks) if (m.Name == name) return m.At;
            _marks.Add((name, now));
            for (int i = _waiting.Count - 1; i >= 0; i--)
            {
                if (_waiting[i].Step != name) continue;
                run.Insert(0, _waiting[i].Action);
                _waiting.RemoveAt(i);
            }
        }
        foreach (var action in run) action();
        return now;
    }

    /// <summary>
    /// Runs <paramref name="action"/> once <paramref name="step"/> is reached: at once (on this
    /// thread) when it already was, else on the thread that marks it, in the order asked.
    /// Work that need not hold up the first frame waits for it this way.
    /// </summary>
    public void WhenReached(string step, Action action)
    {
        lock (_gate)
        {
            if (!_marks.Any(m => m.Name == step))
            {
                _waiting.Add((step, action));
                return;
            }
        }
        action();
    }

    /// <summary>When <paramref name="name"/> was reached, or null.</summary>
    public TimeSpan? At(string name)
    {
        lock (_gate)
            foreach (var m in _marks) if (m.Name == name) return m.At;
        return null;
    }

    /// <summary>Every step in the order it was reached.</summary>
    public IReadOnlyList<(string Name, TimeSpan At)> Marks
    {
        get { lock (_gate) return [.. _marks.OrderBy(m => m.At)]; }
    }

    /// <summary>One line for the log: "first frame 812 ms, home interactive 840 ms, ...".</summary>
    public string Describe() => string.Join(", ", Marks.Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Name} {m.At.TotalMilliseconds:0} ms")));
}

/// <summary>
/// The start-up budgets (docs/perf/budgets.json, "startup"), from the process start, for the
/// published program (precompiled, as installed) on the desk PC, warm: the median of the starts
/// after the first. Measured by scripts/measure-startup.ps1: 0.84 s, 0.84 s and 0.38 s,
/// so about 1.4x, room for a desk that is busy, not for work creeping back.
/// </summary>
public static class StartupBudget
{
    /// <summary>The shell's first frame of Home: laid out and handed to the compositor.</summary>
    public static readonly TimeSpan FirstFrame = TimeSpan.FromMilliseconds(1200);

    /// <summary>Home takes presses: the first frame is done and something on it has focus.</summary>
    public static readonly TimeSpan Interactive = TimeSpan.FromMilliseconds(1250);

    /// <summary>The tray's icon is next to the clock and its message loop runs.</summary>
    public static readonly TimeSpan TrayReady = TimeSpan.FromMilliseconds(600);

    /// <summary>The budgets a timeline missed, in words (none: every step it reached is within its
    /// budget; a step never reached is a miss).</summary>
    public static IReadOnlyList<string> Misses(StartupTimeline timeline, IEnumerable<(string Step, TimeSpan Budget)> budgets)
    {
        var misses = new List<string>();
        foreach (var (step, budget) in budgets)
        {
            if (timeline.At(step) is not { } at) misses.Add($"{step}: never reached");
            else if (at > budget) misses.Add(string.Create(CultureInfo.InvariantCulture, $"{step}: {at.TotalMilliseconds:0} ms > budget {budget.TotalMilliseconds:0} ms"));
        }
        return misses;
    }

    /// <summary>The shell's two budgets.</summary>
    public static IReadOnlyList<(string Step, TimeSpan Budget)> Shell => [(StartupTimeline.FirstFrame, FirstFrame), (StartupTimeline.Interactive, Interactive)];
}

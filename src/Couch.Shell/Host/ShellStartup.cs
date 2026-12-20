using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Couch.Core.Design;
using Couch.Core.Logging;

namespace Couch.Shell.Host;

/// <summary>
/// The shell's start, step by step, from the process start (Core StartupTimeline): each step is
/// logged as it is reached ("startup: first frame at 812 ms"), and with
/// <c>--profile-start FILE</c> the timeline is written to FILE as JSON and the shell closes once
/// the work deferred past Home's first frame has had time to run (scripts/measure-startup.ps1).
/// </summary>
public static class ShellStartup
{
    public const string Argument = "--profile-start";

    private static readonly TimeSpan Offset = OffsetFromProcessStart();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>The steps reached so far (Program.Main is the first).</summary>
    public static StartupTimeline Timeline { get; } = new(() => Offset + Clock.Elapsed);

    private static Serilog.ILogger? _log;

    /// <summary>Marks a step (once) and logs it once the log is open; earlier steps are logged when it opens.</summary>
    public static void Mark(string step)
    {
        if (Timeline.At(step) is not null) return;
        var at = Timeline.Mark(step);
        _log?.Line(string.Create(CultureInfo.InvariantCulture, $"startup: {step} at {at.TotalMilliseconds:0} ms"));
    }

    /// <summary>The shell's log is open: the steps before it go in now.</summary>
    internal static void LogTo(Serilog.ILogger log)
    {
        _log = log;
        foreach (var (name, at) in Timeline.Marks)
            log.Line(string.Create(CultureInfo.InvariantCulture, $"startup: {name} at {at.TotalMilliseconds:0} ms"));
    }

    private static TimeSpan OffsetFromProcessStart()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            var since = DateTime.Now - me.StartTime;
            return since > TimeSpan.Zero ? since : TimeSpan.Zero;
        }
        catch (Exception) { return TimeSpan.Zero; }
    }

    /// <summary>
    /// The first frame and Home taking presses: marked on the window. The first frame is the first
    /// animation frame after the window opened (the frame Home is drawn in); interactive is the first
    /// time something inside the frame has focus once it is drawn.
    /// </summary>
    internal static void Watch(ShellHost host, string[] args)
    {
        var window = host.Window;
        window.Opened += (_, _) =>
        {
            Mark(WindowOpened);
            // The first animation frame's tick lays Home out and hands it to the compositor; the
            // first job after that tick (at input priority, the first moment a press could be
            // handled) is when the first frame is done.
            TopLevel.GetTopLevel(window)?.RequestAnimationFrame(_ =>
            {
                Mark("first frame tick");
                Dispatcher.UIThread.Post(() =>
                {
                    Mark(StartupTimeline.FirstFrame); // runs what waited for it (AfterFirstFrame)
                    // Focus may already be in place before the first frame: Home is interactive with it.
                    if (host.Frame.CurrentPage is { } page && FocusController.Focused(page) is not null) Interactive(host);
                }, DispatcherPriority.Input);
            });
        };
        host.Frame.AddHandler(InputElement.GotFocusEvent, (_, _) =>
        {
            if (Timeline.At(StartupTimeline.FirstFrame) is not null) Interactive(host);
        }, RoutingStrategies.Bubble, true);

        int i = Array.IndexOf(args, Argument);
        if (i < 0) return;
        string file = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : "startup.json";
        // Long enough for what waits for the first frame (the library's first look, the watchers) to start and show in the log.
        var linger = TimeSpan.FromSeconds(4);
        host.Log.Line($"startup: profile to {file}; the shell closes {linger.TotalSeconds:0} s after Home takes presses");
        InteractiveReached += () => DispatcherTimer.RunOnce(() => WriteAndClose(host, file), linger);
        // Never left running.
        DispatcherTimer.RunOnce(() => WriteAndClose(host, file), TimeSpan.FromSeconds(60));
    }

    private static event Action? InteractiveReached;

    /// <summary>How long work deferred past the first frame waits at most (a window never shown, a hidden start).</summary>
    public static readonly TimeSpan DeferAtMost = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Runs <paramref name="action"/> once, on the interface thread at background priority, after
    /// Home's first frame is drawn (at once if it already is), or after <see cref="DeferAtMost"/>
    /// if no frame comes (the window was never shown).
    /// </summary>
    public static void AfterFirstFrame(Action action) => After(Timeline, StartupTimeline.FirstFrame, action, DispatcherPriority.Background);

    /// <summary>The step marked when the shell's window has opened (Watch).</summary>
    public const string WindowOpened = "window opened";

    /// <summary>A pick this long after the window opened went to a Maru already open (a cold one is opened within moments of the window).</summary>
    public static readonly TimeSpan WarmAfter = TimeSpan.FromSeconds(5);

    /// <summary>A crossing from Ondol: what the TV asked for was opened, its film was on screen, its game came in front.</summary>
    public const string PickOpened = "pick opened", FilmOnScreen = "film on screen", GameInFront = "game in front";

    /// <summary>
    /// One step of a crossing from the TV's Ondol, on Maru's own clock (this shell started at the
    /// pick: the agent starts it held then). The last step (the film on screen, or the game in
    /// front) writes one line with the whole crossing, so a run on the TV says where the time
    /// went: "trip: window opened 4610 ms, first frame 4790 ms, pick opened 4620 ms, film on screen
    /// 5300 ms (from Maru's start)". Only once a shell, and only after a pick (a film played from
    /// Home later is not a crossing). The agent's own line ("couch: timings") has the loading screen
    /// and the switch.
    /// </summary>
    public static void Trip(string step)
    {
        if (TripLine(Timeline, step) is { } line) _log?.Line(line);
    }

    /// <summary>Marks the step on <paramref name="timeline"/>; the crossing's line when this step ends it, else null (pure, for tests).</summary>
    public static string? TripLine(StartupTimeline timeline, string step)
    {
        if (step != PickOpened && timeline.At(PickOpened) is null) return null;
        bool done = timeline.At(FilmOnScreen) is not null || timeline.At(GameInFront) is not null;
        timeline.Mark(step);
        if (done || step is not (FilmOnScreen or GameInFront)) return null;
        // A pick into a Maru already open (its window opened well before): timed from the pick,
        // not from a start that may be hours old.
        if (timeline.At(WindowOpened) is { } opened && timeline.At(PickOpened) is { } picked && picked - opened > WarmAfter)
            return string.Create(CultureInfo.InvariantCulture, $"trip (warm): {step} {(timeline.At(step)!.Value - picked).TotalMilliseconds:0} ms after the pick opened (Maru was already open)");
        var parts = new[] { WindowOpened, StartupTimeline.FirstFrame, PickOpened, step }
            .Select(s => (s, at: timeline.At(s))).Where(x => x.at is not null)
            .Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.s} {x.at!.Value.TotalMilliseconds:0} ms"));
        return "trip: " + string.Join(", ", parts) + " (from Maru's start, which is the pick)";
    }

    /// <summary>
    /// Runs <paramref name="action"/> once, on the interface thread, as soon as the window has
    /// opened (at once if it already has), without waiting for Home's first frame; or after
    /// <see cref="DeferAtMost"/> if it never opens. For what the person already asked for before
    /// Maru was on screen (a pick on the TV's Ondol): its own page is then the first one drawn.
    /// </summary>
    public static void AfterWindowOpened(Action action) => After(Timeline, WindowOpened, action, DispatcherPriority.Normal);

    /// <summary>Runs <paramref name="action"/> once when <paramref name="step"/> is reached on <paramref name="timeline"/> (or after <see cref="DeferAtMost"/>), posted at <paramref name="priority"/>.</summary>
    public static void After(StartupTimeline timeline, string step, Action action, DispatcherPriority priority)
    {
        bool ran = false;
        IDisposable? fallback = null;
        void Run()
        {
            fallback?.Dispose();
            if (ran) return;
            ran = true;
            Dispatcher.UIThread.Post(action, priority);
        }
        if (timeline.At(step) is null)
            fallback = DispatcherTimer.RunOnce(Run, DeferAtMost, priority);
        timeline.WhenReached(step, Run);
    }

    private static void Interactive(ShellHost host)
    {
        if (Timeline.At(StartupTimeline.Interactive) is not null) return;
        Mark(StartupTimeline.Interactive);
        host.Log.Line("startup: " + Timeline.Describe());
        InteractiveReached?.Invoke();
    }

    private static bool _written;

    private static void WriteAndClose(ShellHost host, string file)
    {
        if (_written) return;
        _written = true;
        var doc = new
        {
            date = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            marks = Timeline.Marks.Select(m => new { name = m.Name, ms = Math.Round(m.At.TotalMilliseconds, 1) }),
            misses = StartupBudget.Misses(Timeline, StartupBudget.Shell),
        };
        try
        {
            string full = Path.GetFullPath(file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            host.Log.Line($"startup: profile written to {full}");
        }
        catch (Exception ex) { host.Log.Warn($"startup: the profile could not be written ({ex.Message})"); }
        host.Window.Close();
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Design;
using Couch.Core.Input;
using Couch.Core.Logging;
using Couch.Shell.Host;
using Couch.Shell.Input;

namespace Couch.Shell.Capture;

/// <summary>
/// <c>Maru.exe --profile-nav FILE [--profile-4k] [--profile-only NAME,...]</c>: the real shell
/// (real pages, this PC's library, the data folder MARU_DATA_ROOT points at) full screen on the
/// main display, driven by a scripted controller through the same GamepadNavigator, router and
/// repeat timing as a real pad held by a person, while every frame is timed. No agent link, no
/// sound, the real controller is not read. With <c>--profile-4k</c> the window is sized to
/// 3840 x 2160 physical pixels past the screen's edge, so every frame costs what it costs on the
/// 4K TV. The report (FILE) has, per sequence: frame intervals (p50/p95/p99, frames over 16.7 ms,
/// frames dropped at 60 Hz), interface-thread stalls over 8 ms, Avalonia's own layout, render and
/// composition times (its "Avalonia.Diagnostic.Meter"), the time each move took to handle, GC
/// collections and bytes allocated, and how many pictures were decoded and blurred.
/// </summary>
public static class NavProfile
{
    public const string Argument = "--profile-nav";
    public const string FourK = "--profile-4k";
    public const string Only = "--profile-only";

    /// <summary>
    /// The sequences again while background work runs the whole time (a games look with its
    /// online look and a films look, over and over, plus a stand-in online look: slow answers,
    /// then JSON to read and a picture to decode, as the enricher does), so a report says whether
    /// that work reaches the interface thread or the frames.
    /// </summary>
    public const string Background = "--profile-background";

    /// <summary>
    /// <c>--profile-soak MINUTES</c>: the sequences again and again, each round followed by a minute
    /// at rest on Home, until the minutes are up; after each round the memory is written down
    /// (private bytes, the managed heap after a full collection, the picture caches, handles), so a
    /// cache that keeps growing shows. The report's table is the last round.
    /// </summary>
    public const string Soak = "--profile-soak";

    /// <summary>
    /// <c>--profile-offscreen</c>: the window at 3840 x 2160 far outside every screen, never
    /// activated (the screensaver measure's way), so a long soak shows nothing on the desk. Frame
    /// times then mean nothing (Windows composes nothing); memory and stalls do.
    /// </summary>
    public const string OffScreen = "--profile-offscreen";

    /// <summary>The minutes after <see cref="Soak"/>, or 0.</summary>
    public static double SoakMinutes(string[] args)
    {
        int i = Array.IndexOf(args, Soak);
        return i >= 0 && i + 1 < args.Length && double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double m) && m > 0 ? m : 0;
    }

    public static string? FileFrom(string[] args)
    {
        int i = Array.IndexOf(args, Argument);
        if (i < 0) return null;
        return i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : "nav-profile.txt";
    }
}

/// <summary>The controller the profile holds: whatever the script set last.</summary>
public sealed class ScriptedGamepad : IGamepad
{
    public static readonly GamepadState Idle = new(true, GamepadButtons.None, 0, 0);

    private GamepadState _state = Idle;

    public GamepadState State
    {
        get => _state;
        set
        {
            _state = value;
            // When a press went down, for the wait until the shell acts on it.
            if (value != Idle) Volatile.Write(ref _pressedAt, Stopwatch.GetTimestamp());
        }
    }

    private long _pressedAt;

    /// <summary>When the press not acted on yet went down (0: none), asked once.</summary>
    public long TakePress() => Interlocked.Exchange(ref _pressedAt, 0);

    public GamepadState Read() => State;
}

/// <summary>One sequence's numbers.</summary>
internal sealed record ProfileResult(string Name, FrameStats Frames, FrameStats Ticks, IReadOnlyList<(double At, double Ms)> Stalls,
    IReadOnlyDictionary<string, FrameStats> Meters, int Moves, FrameStats MoveTime, FrameStats PressWait, int Gen0, int Gen1, int Gen2,
    long AllocatedBytes, int Decodes, int Blurs, double Seconds, string TopAllocations,
    double PrivateMb = 0, double ArtKeptMb = -1, int BackgroundLooks = 0, string Focus = "", string SlowDraws = "", double GcPauseMs = 0)
{
    /// <summary>Frames drawn in each tenth of a second: a row that never falls to 0 is something moving nobody asked for.</summary>
    public string DrawsPerTenth { get; init; } = "";
}

/// <summary>
/// The runtime's allocation samples (one about every 100 KB allocated, with the type that crossed
/// the line), so the report can say what a sequence allocated most.
/// </summary>
internal sealed class AllocationSampler : System.Diagnostics.Tracing.EventListener
{
    private readonly ConcurrentDictionary<string, long> _bytes = new();
    public volatile bool Recording;

    protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose, (System.Diagnostics.Tracing.EventKeywords)0x1); // GC
    }

    protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
    {
        if (!Recording || e.EventName is null || !e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) || e.Payload is null || e.PayloadNames is null) return;
        int t = e.PayloadNames.IndexOf("TypeName"), a = e.PayloadNames.IndexOf("AllocationAmount64");
        string type = t >= 0 ? e.Payload[t] as string ?? "?" : "?";
        long amount = a >= 0 && e.Payload[a] is ulong u ? (long)u : 100_000;
        _bytes.AddOrUpdate(type, amount, (_, v) => v + amount);
    }

    public string TakeTop(int n)
    {
        var top = _bytes.OrderByDescending(kv => kv.Value).Take(n).Select(kv => string.Create(CultureInfo.InvariantCulture, $"{kv.Key} {kv.Value / 1048576.0:0.0} MB"));
        string text = string.Join(", ", top);
        _bytes.Clear();
        return text;
    }
}

/// <summary>Runs the script and writes the report. Lives on the interface thread.</summary>
internal sealed partial class NavProfiler
{
    private readonly ShellHost _host;
    private readonly ScriptedGamepad _pad;
    private readonly string _file;
    private readonly bool _fourK;
    private readonly HashSet<string>? _only;
    private readonly List<(long Start, long End)> _frames = [];
    private readonly List<double> _moveTimes = [];
    // From a button going down to the shell acting on it (how long the pad's reading waits).
    private readonly List<double> _pressWaits = [];
    private readonly ConcurrentQueue<(string Name, double Ms, long At)> _meters = new();
    private readonly ConcurrentQueue<(long At, double Ms)> _stalls = new();
    private MeterListener? _listener;
    private readonly AllocationSampler _allocations = new();
    private volatile bool _recording;
    private long _lastFrame, _sequenceStart;
    private int _moves;

    private readonly bool _background;

    private readonly double _soakMinutes;

    public NavProfiler(ShellHost host, ScriptedGamepad pad, string file, bool fourK, IEnumerable<string>? only, bool background = false, double soakMinutes = 0)
    {
        _soakMinutes = soakMinutes;
        _host = host;
        _pad = pad;
        _file = Path.GetFullPath(file);
        _fourK = fourK;
        _background = background;
        _only = only is null ? null : new HashSet<string>(only, StringComparer.OrdinalIgnoreCase);
        host.ActionDispatched += (action, ticks) =>
        {
            if (pad.TakePress() is var down and not 0 && _recording) _pressWaits.Add(Stopwatch.GetElapsedTime(down, ticks).TotalMilliseconds);
            if (!_recording || action is not (NavAction.Up or NavAction.Down or NavAction.Left or NavAction.Right)) return;
            _moves++;
            _moveTimes.Add(Stopwatch.GetElapsedTime(ticks).TotalMilliseconds);
        };
    }

    // ---- the script ----

    private const short Full = short.MaxValue;

    private static GamepadState Stick(NavAction d) => d switch
    {
        NavAction.Right => new(true, GamepadButtons.None, Full, 0),
        NavAction.Left => new(true, GamepadButtons.None, -Full, 0),
        NavAction.Up => new(true, GamepadButtons.None, 0, Full),
        _ => new(true, GamepadButtons.None, 0, -Full),
    };

    private async Task Hold(NavAction direction, int ms)
    {
        _pad.State = Stick(direction);
        await Task.Delay(ms);
        _pad.State = ScriptedGamepad.Idle;
        await Task.Delay(80);
    }

    private async Task Tap(NavAction direction, int gapMs)
    {
        _pad.State = Stick(direction);
        await Task.Delay(50);
        _pad.State = ScriptedGamepad.Idle;
        await Task.Delay(gapMs);
    }

    private async Task Button(GamepadButtons button, int gapMs)
    {
        _pad.State = new GamepadState(true, button, 0, 0);
        await Task.Delay(60);
        _pad.State = ScriptedGamepad.Idle;
        await Task.Delay(gapMs);
    }

    /// <summary>Back to Home with focus on its first row's first tile, everything settled.</summary>
    private async Task GoHome(int tabsRight = 0, bool toFirstRow = true, bool keepPage = false)
    {
        if (!keepPage)
        {
            // Back to Home and shown (TrimTo only drops pages, for a caller that shows the next one:
            // after a page opened on top, Home was the current page but the other still showed).
            _host.Frame.CloseAllOverlays();
            _host.Frame.Pages.BackToRoot();
            await Task.Delay(400);
        }
        FocusController.FocusInitial(_host.Frame.CurrentPage!, null);
        await Task.Delay(300);
        for (int i = 0; i < tabsRight; i++) await Button(GamepadButtons.RightShoulder, 900);
        if (toFirstRow)
        {
            // Up to the shelf (or nothing), then one Down: the first row.
            await Tap(NavAction.Up, 300);
            await Tap(NavAction.Up, 300);
            await Tap(NavAction.Down, 300);
        }
        await Task.Delay(1200); // glides, the shelf's settle, art and blur
    }

    // --profile-motion (MotionAudit.cs, tester builds only): its own transitions, each read frame by frame.
    partial void AddMotion(ref IEnumerable<(string Name, Func<Task> Setup, Func<Task> Run)> sequences);
    partial void StartTrace(string name);
    partial void TraceFrame();
    partial void EndTrace();

    private IEnumerable<(string Name, Func<Task> Setup, Func<Task> Run)> All()
    {
        // Before everything else, and only when asked for: a tab is new once in a run.
        var first = Visits().Where(v => _only?.Contains(v.Name) == true || _only?.Contains("visits") == true);
        var all = first.Concat(Sequences()).Concat(PreviewSequences());
        AddMotion(ref all);
        return all;
    }

    /// <summary>
    /// RB along the tabs from Home, one sequence per tab: the first time in this run (its page never
    /// built, its covers not decoded) and again after going back to Home. Ask for them by name, or all with "visits".
    /// </summary>
    private IEnumerable<(string Name, Func<Task> Setup, Func<Task> Run)> Visits()
    {
        foreach (var when in new[] { "first", "again" })
            for (int i = 1; i < ShellRoutes.Tabs.Count; i++)
            {
                bool start = i == 1;
                yield return ($"{when}-visit-{ShellRoutes.Tabs[i]}", async () =>
                {
                    if (start) await GoHome(toFirstRow: false);
                    if (start) await Task.Delay(5000); // a look at Home first (ReadyTabs has its turn)
                    await Task.Delay(1500);
                }, () => Button(GamepadButtons.RightShoulder, 1500));
            }
    }

    private IEnumerable<(string Name, Func<Task> Setup, Func<Task> Run)> Sequences()
    {
        yield return ("idle-home", () => GoHome(), () => Task.Delay(2000));
        yield return ("home-row-hold-right", () => GoHome(), async () => { await Hold(NavAction.Right, 3000); await Task.Delay(600); });
        yield return ("home-fast-down-up", () => GoHome(), async () =>
        {
            for (int k = 0; k < 3; k++)
                foreach (var d in new[] { NavAction.Down, NavAction.Down, NavAction.Up, NavAction.Up })
                    await Tap(d, 70);
            await Task.Delay(600);
        });
        yield return ("home-shelf-collapse", () => GoHome(), async () =>
        {
            for (int k = 0; k < 2; k++)
            {
                await Tap(NavAction.Up, 550);   // the shelf (full size)
                await Tap(NavAction.Down, 550); // the first row
                await Tap(NavAction.Down, 550); // the second row: the shelf goes compact
                await Tap(NavAction.Up, 550);   // back: full size again
            }
        });
        yield return ("games-row-hold-right", () => GoHome(tabsRight: 1), async () => { await Hold(NavAction.Right, 3000); await Task.Delay(600); });
        yield return ("games-fast-down-up", () => GoHome(tabsRight: 1), async () =>
        {
            for (int k = 0; k < 3; k++)
                foreach (var d in new[] { NavAction.Down, NavAction.Down, NavAction.Up, NavAction.Up })
                    await Tap(d, 70);
            await Task.Delay(600);
        });
        yield return ("games-shelf-collapse", () => GoHome(tabsRight: 1), async () =>
        {
            for (int k = 0; k < 2; k++)
            {
                await Tap(NavAction.Up, 550);
                await Tap(NavAction.Down, 550);
                await Tap(NavAction.Down, 550);
                await Tap(NavAction.Up, 550);
            }
        });
        yield return ("watch-hold-down-right", () => GoHome(tabsRight: 2), async () =>
        {
            await Hold(NavAction.Down, 2000);
            await Hold(NavAction.Up, 2000);
            await Hold(NavAction.Right, 3000);
            await Task.Delay(600);
        });
        yield return ("watch-fast-down-up", () => GoHome(tabsRight: 2), async () =>
        {
            for (int k = 0; k < 3; k++)
                foreach (var d in new[] { NavAction.Down, NavAction.Down, NavAction.Up, NavAction.Up })
                    await Tap(d, 70);
            await Task.Delay(600);
        });
        yield return ("films-grid-hold", async () =>
        {
            await GoHome(tabsRight: 2, toFirstRow: false);
            _host.Navigate(ShellRoutes.Films);
            await Task.Delay(1500);
        }, async () =>
        {
            await Hold(NavAction.Right, 2000);
            await Hold(NavAction.Down, 2000);
            await Hold(NavAction.Left, 2000);
            await Hold(NavAction.Up, 2000);
            await Task.Delay(600);
        });
        // The whole films list, held down from its top: the frames, then (on its own, since looking costs
        // time) how many of the covers on screen are still bare, and how soon after stopping none is.
        yield return ("films-long-hold", OpenFilms, async () => { await Hold(NavAction.Down, 5000); await Task.Delay(600); });
        yield return ("films-covers", OpenFilms, () => WatchCovers(NavAction.Down, 5000));
        yield return ("films-covers-back", () => Task.Delay(300), () => WatchCovers(NavAction.Up, 5000));
        yield return ("tab-switches", () => GoHome(toFirstRow: false), async () =>
        {
            for (int i = 0; i < 4; i++) await Button(GamepadButtons.RightShoulder, 700);
            for (int i = 0; i < 4; i++) await Button(GamepadButtons.LeftShoulder, 700);
            await Task.Delay(600);
        });

        // ---- the features of 1.0.0-rc.2 ----
        // Home's rows down to Recently added to Watch, along it and back.
        yield return ("home-watch-rows", () => GoHome(), async () =>
        {
            for (int i = 0; i < 3; i++) await Tap(NavAction.Down, 450);
            await Hold(NavAction.Right, 2000);
            await Hold(NavAction.Left, 2000);
            await Hold(NavAction.Up, 1500);
            await Task.Delay(600);
        });
        // The Games space and grid on a library with completion and rating marks (seeded in the copy).
        yield return ("games-space-marked", async () => { SeedMarks(); await GoHome(tabsRight: 1); }, async () =>
        {
            await Hold(NavAction.Right, 3000);
            for (int k = 0; k < 2; k++)
                foreach (var d in new[] { NavAction.Down, NavAction.Down, NavAction.Up, NavAction.Up })
                    await Tap(d, 70);
            await Task.Delay(600);
        });
        yield return ("games-grid-marked", async () =>
        {
            SeedMarks();
            await GoHome(tabsRight: 1, toFirstRow: false);
            _host.Navigate(ShellRoutes.GameGrid);
            await Task.Delay(1500);
        }, async () =>
        {
            await Hold(NavAction.Right, 2000);
            await Hold(NavAction.Down, 2000);
            await Hold(NavAction.Left, 2000);
            await Hold(NavAction.Up, 2000);
            await Task.Delay(600);
        });
        // The films grid with every other film identified by hand (pinned in the copy).
        yield return ("films-grid-pinned", async () =>
        {
            SeedPins();
            await GoHome(tabsRight: 2, toFirstRow: false);
            _host.Navigate(ShellRoutes.Films);
            await Task.Delay(1500);
        }, async () =>
        {
            await Hold(NavAction.Right, 2000);
            await Hold(NavAction.Down, 2000);
            await Hold(NavAction.Left, 2000);
            await Hold(NavAction.Up, 2000);
            await Task.Delay(600);
        });
        // A game's details page opening (as A on a tile does), its marks chips and art, and Back; four games.
        yield return ("game-details-open", async () => { SeedMarks(); await GoHome(tabsRight: 1, toFirstRow: false); }, async () =>
        {
            foreach (var game in Games().Take(4))
            {
                _host.Navigate(ShellRoutes.GameDetails, game.Id);
                await Task.Delay(1200);
                _host.Frame.GoBack();
                await Task.Delay(700);
            }
        });
        // A film's details page opening, and Back; up to four films.
        yield return ("film-details-open", () => GoHome(tabsRight: 2, toFirstRow: false), async () =>
        {
            if (Pages.Media.MediaShell.Current is not { } media) return;
            foreach (var film in media.Library.Films().Take(4))
            {
                Pages.Media.MediaNavigation.Go(media, new Pages.Media.OpenFilm(film.Id));
                await Task.Delay(1200);
                _host.Frame.GoBack();
                await Task.Delay(700);
            }
        });
        // ---- first opens of the Watch pages, Search, Settings and the quick menu ----
        // Watch's line of places: Up to it, Right to Films (made the first time), Left to Up next and
        // Right again (kept), then B; twice, the second time with everything made.
        yield return ("watch-places", () => GoHome(tabsRight: 2, toFirstRow: false), async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                foreach (var d in new[] { NavAction.Up, NavAction.Right, NavAction.Left, NavAction.Right, NavAction.Down, NavAction.Down }) await Tap(d, 1200);
                await Button(GamepadButtons.B, 1200);
            }
        });
        // Watch opened on Films and on Shows, and Back; three times each.
        foreach (var (name, route) in new[] { ("films-open", ShellRoutes.Films), ("shows-open", ShellRoutes.Shows) })
            yield return (name, () => GoHome(tabsRight: 2, toFirstRow: false), async () =>
            {
                for (int i = 0; i < 3; i++)
                {
                    _host.Navigate(route);
                    await Task.Delay(1200);
                    _host.Frame.GoBack();
                    await Task.Delay(700);
                }
            });
        // A show's page opening, and Back; the shows in turn, four opens.
        yield return ("show-page-open", () => GoHome(tabsRight: 2, toFirstRow: false), async () =>
        {
            if (Pages.Media.MediaShell.Current is not { } media || media.Library.Shows() is not { Count: > 0 } shows) return;
            for (int i = 0; i < 4; i++)
            {
                Pages.Media.MediaNavigation.Go(media, new Pages.Media.OpenShow(shows[i % shows.Count].Id));
                await Task.Delay(1200);
                _host.Frame.GoBack();
                await Task.Delay(700);
            }
        });
        // Search opened, four letters of a game's name typed one by one (results follow every key) and
        // taken back one by one, and Back; twice.
        yield return ("search-type", () => GoHome(toFirstRow: false), async () =>
        {
            string word = new string((Games().FirstOrDefault()?.Name ?? "the game").Where(char.IsLetter).Take(4).ToArray()).ToLowerInvariant();
            for (int i = 0; i < 2; i++)
            {
                _host.Navigate(ShellRoutes.Search);
                await Task.Delay(1200);
                if (_host.Frame.CurrentPage is Pages.Search.SearchPage search)
                {
                    foreach (char c in word) { search.TypeText(c.ToString()); await Task.Delay(300); }
                    foreach (char _ in word) { search.Keyboard.Erase(); await Task.Delay(300); }
                }
                _host.Frame.GoBack();
                await Task.Delay(700);
            }
        });
        // Settings opened, down its groups one by one (each shows its rows), and Back; twice.
        yield return ("settings-pages", () => GoHome(toFirstRow: false), async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                _host.Navigate(ShellRoutes.Settings);
                await Task.Delay(1200);
                for (int k = 0; k < 8; k++) await Tap(NavAction.Down, 350);
                _host.Frame.GoBack();
                await Task.Delay(700);
            }
        });
        // The quick menu opened (a dry run: no agent) and closed; three times.
        yield return ("quick-menu", () => GoHome(), async () =>
        {
            for (int i = 0; i < 3; i++)
            {
                _host.QuickMenu.Open("the profile");
                await Task.Delay(900);
                if (_host.QuickMenu.IsOpen) _host.QuickMenu.Toggle("the profile");
                await Task.Delay(700);
            }
        });
        // Surprise me four times: the shelf cross-fades to the pick and focus goes to its Play (never pressed).
        yield return ("surprise-me", () => GoHome(tabsRight: 1), async () =>
        {
            for (int i = 0; i < 4; i++)
            {
                if (_host.Frame.CurrentPage is Pages.Games.GamesSpacePage space) space.SurpriseMe();
                await Task.Delay(1100);
            }
        });
        // The films library says it changed, with nothing in it different (Plex's answers and logos in
        // the first seconds of every start), while Home is on screen; eight times.
        yield return ("home-films-told", () => GoHome(), async () =>
        {
            for (int i = 0; i < 8; i++)
            {
                Pages.Home.HomeRoutes.For(_host).FilmChanges.Changed("the profile: nothing different");
                await Task.Delay(500);
            }
        });
        // X on a game: the options sheet slides in, focus walks down it, B closes it; three times.
        yield return ("options-sheet", () => GoHome(tabsRight: 1), async () =>
        {
            for (int i = 0; i < 3; i++)
            {
                await Button(GamepadButtons.X, 500);
                for (int k = 0; k < 3; k++) await Tap(NavAction.Down, 150);
                await Button(GamepadButtons.B, 600);
                await Tap(NavAction.Right, 300);
            }
        });
        // Open on your phone: the QR sheet over a game's details, focus down its pages (a new code each), closed; twice.
        yield return ("qr-sheet", async () =>
        {
            await GoHome(tabsRight: 1, toFirstRow: false);
            if (LinkedGame() is { } game) _host.Navigate(ShellRoutes.GameDetails, game.Id);
            await Task.Delay(1200);
        }, async () =>
        {
            if (_host.Frame.CurrentPage is not Pages.Games.GameDetailsPage details || LinkedGame() is not { } game) return;
            for (int i = 0; i < 2; i++)
            {
                Pages.Games.GameLinksSheet.Open(details, game);
                await Task.Delay(500);
                for (int k = 0; k < 3; k++) await Tap(NavAction.Down, 250);
                for (int k = 0; k < 3; k++) await Tap(NavAction.Up, 250);
                await Button(GamepadButtons.B, 600);
            }
        });

        // ---- the rows and pages of 2026-11-17 ----
        // Home's Continue row (games, films and episodes in one) with progress bars on the films
        // stopped part-way (seeded in the copy), along it and back.
        yield return ("home-continue-progress", async () => { SeedProgress(); SeedPlays(); await GoHome(); }, async () =>
        {
            await Hold(NavAction.Right, 3000);
            await Hold(NavAction.Left, 3000);
            await Task.Delay(600);
        });
        // The Games space's rows one by one, the smart ones among them (played games seeded in the copy):
        // down to the last, a step along each, and back up.
        yield return ("games-smart-rows", async () => { SeedPlays(); await GoHome(tabsRight: 1); }, async () =>
        {
            for (int i = 0; i < 8; i++)
            {
                await Tap(NavAction.Down, 350);
                await Tap(NavAction.Right, 150);
                await Tap(NavAction.Right, 150);
            }
            await Hold(NavAction.Up, 2500);
            await Task.Delay(600);
        });
        // Steam's rows on the Games space: Downloads on top with their progress bars and Not installed
        // at the foot (sample activity, as the manifests' 5 s poll finds it), the downloads moving on
        // every second while the person moves around (five times the poll's pace).
        yield return ("games-steam-rows", async () =>
        {
            await GoHome(tabsRight: 1, toFirstRow: false);
            ShowSteam(0);
            await Task.Delay(300);
            await GoHome(toFirstRow: true, keepPage: true);
        }, async () =>
        {
            int step = 0;
            var ticks = DispatcherTimer.Run(() => { ShowSteam(++step); return true; }, TimeSpan.FromSeconds(1));
            try
            {
                await Hold(NavAction.Right, 2000);
                for (int i = 0; i < 8; i++) await Tap(NavAction.Down, 300);
                await Hold(NavAction.Right, 2000);
                await Hold(NavAction.Up, 2500);
                await Task.Delay(600);
            }
            finally
            {
                ticks.Dispose();
                if (Pages.Home.HomeRoutes.For(_host).Steam is { } steam) await steam.ShowReal();
            }
        });
        // Home's Apps row (the web apps, the last row): down to it, along it and back.
        yield return ("home-apps-row", () => GoHome(), async () =>
        {
            for (int i = 0; i < 6; i++) await Tap(NavAction.Down, 350);
            await Hold(NavAction.Right, 2000);
            await Hold(NavAction.Left, 2000);
            await Hold(NavAction.Up, 2000);
            await Task.Delay(600);
        });
        // The play stats page: opened by route, down it and back, closed; twice.
        yield return ("stats-page", async () => { SeedPlays(); await GoHome(toFirstRow: false); }, async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                _host.Navigate(ShellRoutes.Stats);
                await Task.Delay(1200);
                await Hold(NavAction.Down, 2000);
                await Hold(NavAction.Up, 1500);
                _host.Frame.GoBack();
                await Task.Delay(700);
            }
        });
        // Home with three controllers in the status corner, a battery changing four times a second
        // (sample pads: no pad is read) while the person moves along a row and back.
        yield return ("controller-pill", async () => { ShellPads.Set(ShellPads.SampleThree); await GoHome(); }, async () =>
        {
            int n = 0;
            var ticks = DispatcherTimer.Run(() => { ShellPads.Set(PadsAt(++n)); return true; }, TimeSpan.FromMilliseconds(250));
            try
            {
                await Hold(NavAction.Right, 3000);
                await Hold(NavAction.Left, 2000);
                await Task.Delay(600);
            }
            finally
            {
                ticks.Dispose();
                ShellPads.Set(PadSnapshot.Empty);
            }
        });
    }

    private async Task OpenFilms()
    {
        await GoHome(tabsRight: 2, toFirstRow: false);
        _host.Navigate(ShellRoutes.Films);
        await Task.Delay(2500);
    }

    private readonly List<string> _notes = [];

    /// <summary>Holds a direction in a grid of covers and says how the covers kept up.</summary>
    private async Task WatchCovers(NavAction direction, int ms)
    {
        var grid = _host.Frame.CurrentPage!.GetVisualDescendants().OfType<Design.Controls.FloorGrid>().FirstOrDefault(g => g.IsEffectivelyVisible);
        if (grid?.FindAncestorOfType<ScrollViewer>() is not { } scroller) { _notes.Add("covers: no grid on this page"); return; }
        const double pitch = DesignTokens.Floor.ShelfPitch;
        (int Slots, int Bare) Look()
        {
            double top = scroller.Offset.Y - grid.Margin.Top, foot = top + scroller.Viewport.Height;
            int first = Math.Max(0, (int)Math.Floor(top / pitch)), last = (int)Math.Floor(foot / pitch);
            int slots = 0, with = 0;
            for (int r = first; r <= last; r++) if (r * pitch < grid.Bounds.Height) slots += DesignTokens.Floor.GridColumns;
            foreach (var c in grid.Children)
                if (c is Design.Controls.CouchTile { Source: not null } t && t.Bounds.Width > 0 && (int)Math.Round(t.Bounds.Y / pitch) is var r && r >= first && r <= last) with++;
            return (slots, Math.Max(0, slots - with));
        }
        int looks = 0, slots = 0, bare = 0, worst = 0;
        void Count() { var (s, b) = Look(); looks++; slots += s; bare += b; worst = Math.Max(worst, b); }
        _pad.State = Stick(direction);
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < ms) { await Task.Delay(50); Count(); }
        _pad.State = ScriptedGamepad.Idle;
        clock.Restart();
        // The last row of the list may be a short one: at most a row's worth less one stays bare there.
        double still = -1;
        int before = int.MaxValue;
        while (clock.ElapsedMilliseconds < 6000)
        {
            int now = Look().Bare;
            if (now < before) { before = now; still = clock.Elapsed.TotalMilliseconds; }
            if (now == 0) break;
            await Task.Delay(10);
        }
        string note = Inv($"covers, held {direction}: {100.0 * bare / Math.Max(1, slots):0.0} % bare on screen on average ({looks} looks, at worst {worst}); after stopping, {before} bare, the last one filled at {still:0} ms; at offset {scroller.Offset.Y:0}");
        _notes.Add(note);
        _host.Log.Line("profile: " + note);
        await Task.Delay(300);
    }

    /// <summary>The sample pads with the DualSense's battery at another step each time, so every call is a change.</summary>
    private static PadSnapshot PadsAt(int n)
    {
        var pads = ShellPads.SampleThree.Pads.ToList();
        int percent = 5 + n * 7 % 90;
        var level = percent < 20 ? BatteryLevel.Low : percent < 60 ? BatteryLevel.Medium : BatteryLevel.Full;
        pads[1] = pads[1] with { Battery = new PadBattery(level, percent) };
        return new PadSnapshot(pads, ShellPads.SampleThree.Family);
    }

    /// <summary>Steam's sample activity with the downloads <paramref name="step"/> seconds further on (and the sample owned games), on the shell's own Steam state.</summary>
    private void ShowSteam(int step)
    {
        if (Pages.Home.HomeRoutes.For(_host).Steam is not { } steam) return;
        var a = Pages.Games.SteamSamples.Activity();
        var moved = a.Downloads.Select(d => d.Activity == Couch.Library.Import.SteamAppActivity.Paused ? d
            : d with { BytesDownloaded = Math.Min(d.BytesToDownload, d.BytesDownloaded + step * (d.BytesToDownload / 200)) }).ToList();
        steam.Show(a with { Downloads = moved }, step == 0 ? Pages.Games.SteamSamples.Owned() : null);
    }

    private bool _seededProgress, _seededPlays;

    /// <summary>Films stopped part-way (up to six, 20 to 70 % in), in the copy only: Continue's progress bars.</summary>
    private void SeedProgress()
    {
        if (_seededProgress) return;
        _seededProgress = true;
        if (!OnACopy || Pages.Media.MediaShell.Current?.FileMemory is not Couch.Media.Data.MediaDatabase db)
        {
            _host.Log.Line("profile: no progress seeded (not a copy of the data, or no media side)");
            return;
        }
        int seeded = 0;
        var now = DateTime.UtcNow;
        foreach (var film in db.Films().Take(6))
        {
            if (db.FilesOfFilm(film.Id).FirstOrDefault() is not { } file) continue;
            const double duration = 5400;
            db.SavePlayState(file.Id, new Couch.Media.Data.PlayState(duration * (0.2 + 0.1 * seeded), duration, 0, now.AddHours(-1 - seeded * 5)));
            seeded++;
        }
        Pages.Home.HomeRoutes.For(_host).FilmChanges.Changed("the profile's progress");
        _host.Log.Line($"profile: {seeded} film(s) stopped part-way in the copy");
    }

    /// <summary>Three plays each for every third game (up to twelve) over the last weeks, in the copy only: Continue, Recently played and the stats.</summary>
    private void SeedPlays()
    {
        if (_seededPlays) return;
        _seededPlays = true;
        var ctx = Pages.Home.HomeRoutes.For(_host);
        if (!OnACopy || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) || ctx.Library.AllSessions().Count > 0)
        {
            _host.Log.Line($"profile: plays left as they are ({ctx.Library.AllSessions().Count} sessions{(OnACopy ? "" : "; not a copy of the data")})");
            return;
        }
        var library = new Couch.Library.Data.SqliteGameLibrary(Couch.Library.Data.SqliteGameLibrary.DefaultPath(Couch.Platform.Windows.WindowsAppPaths.Create()), Serilog.Core.Logger.None);
        var games = ctx.Library.Games;
        var now = DateTime.UtcNow;
        int n = 0;
        for (int i = 0; i < games.Count && n < 12; i += 3, n++)
            for (int k = 0; k < 3; k++)
                library.RecordPlay(games[i].Id, now.AddDays(-(n * 2 + k * 9)).AddHours(-k), TimeSpan.FromMinutes(40 + 25 * ((n + k) % 4)));
        ctx.Library.Reload();
        _host.Log.Line($"profile: 3 plays each for {n} game(s) in the copy");
    }

    /// <summary>
    /// The shelf's ambient preview, with made-up frames at its real size
    /// and rate:
    /// what a playing preview costs the interface (the copy, the upload, drawing it under the
    /// scrims), and that moving on while one plays costs nothing extra. The decoding itself is
    /// mpv's, on its own threads, and is not in these numbers.
    /// </summary>
    private IEnumerable<(string Name, Func<Task> Setup, Func<Task> Run)> PreviewSequences()
    {
        async Task Rest()
        {
            await GoHome(tabsRight: 1);
            await Task.Delay(DesignTokens.Preview.Settle + TimeSpan.FromMilliseconds(1500)); // the settle, then frames
            _host.Log.Line($"profile: a preview is {(PreviewPlaying() ? "playing" : "NOT playing")} on the Games shelf");
        }
        // At rest with a preview playing: 30 new frames a second under the scrims.
        yield return ("games-preview-idle", Rest, () => Task.Delay(3000));
        // Moving on while one plays: each press takes it away in the same frame.
        yield return ("games-preview-moves", Rest, async () =>
        {
            for (int i = 0; i < 4; i++) await Tap(NavAction.Right, 400);
            await Hold(NavAction.Right, 2000);
            await Task.Delay(600);
        });
    }

    private bool PreviewPlaying() =>
        _host.Frame.CurrentPage is { } page && Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(page).OfType<Design.Controls.TopShelf>().Any(s => s.PreviewShowing);

    private IReadOnlyList<Couch.Library.Games.Game> Games() => Pages.Home.HomeRoutes.For(_host).Library.Games;

    /// <summary>A game with more than one page to open on a phone (the QR sheet).</summary>
    private Couch.Library.Games.Game? LinkedGame() => Games().FirstOrDefault(g => Couch.Library.Games.GameLinks.For(g).Count > 1);

    /// <summary>The run is on a copy of the data (scripts/profile-nav.ps1 sets MARU_DATA_ROOT), so the profile may add to it.</summary>
    private static bool OnACopy => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MARU_DATA_ROOT"));

    private bool _seededMarks, _seededPins;

    /// <summary>Completion and rating on every other game, in the copy only (left as they are when it has marks).</summary>
    private void SeedMarks()
    {
        if (_seededMarks) return;
        _seededMarks = true;
        var ctx = Pages.Home.HomeRoutes.For(_host);
        if (!OnACopy || ctx.Marks.All.Count > 0)
        {
            _host.Log.Line($"profile: marks left as they are ({ctx.Marks.All.Count} games marked{(OnACopy ? "" : "; not a copy of the data")})");
            return;
        }
        var statuses = Enum.GetValues<Couch.Library.Games.CompletionStatus>();
        var games = ctx.Library.Games;
        for (int i = 0; i < games.Count; i += 2)
        {
            ctx.Marks.SetCompletion(games[i].Id, statuses[i / 2 % statuses.Length]);
            ctx.Marks.SetRating(games[i].Id, 1 + i / 2 % 5);
        }
        _host.Log.Line($"profile: marked {(games.Count + 1) / 2} of {games.Count} games in the copy");
    }

    /// <summary>Every other film identified by hand (pinned to its own TMDB entry), in the copy only.</summary>
    private void SeedPins()
    {
        if (_seededPins) return;
        _seededPins = true;
        if (!OnACopy || Pages.Media.MediaShell.Current?.FileMemory is not Couch.Media.Data.MediaDatabase db)
        {
            _host.Log.Line("profile: films left unpinned (not a copy of the data, or no media side)");
            return;
        }
        var films = db.Films();
        int pinned = 0;
        for (int i = 0; i < films.Count; i += 2)
            if (db.PinFilm(films[i].Id, films[i].TmdbId ?? 900_000 + i, films[i].Title, films[i].Year)) pinned++;
        _host.Log.Line($"profile: pinned {pinned} of {films.Count} films in the copy");
    }

    // ---- background work during the sequences (--profile-background) ----

    private CancellationTokenSource? _backgroundStop;
    private int _looks, _standIns;

    private void StartBackground()
    {
        _backgroundStop = new CancellationTokenSource();
        var stop = _backgroundStop.Token;
        var ctx = Pages.Home.HomeRoutes.For(_host);
        _host.Log.Line("profile: background work runs through every sequence (games and films looks, a stand-in online look)");
        // The real looks, back to back, started from the interface thread as the library's own looks are.
        _ = Dispatcher.UIThread.InvokeAsync(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var games = ctx.Library.RefreshInBackgroundAsync();
                    var films = Pages.Media.MediaShell.Current is { } media && media.Scan.HasFolders ? media.Scan.RescanAsync() : Task.CompletedTask;
                    await Task.WhenAll(games, films);
                }
                catch (Exception ex) { _host.Log.Warn("profile: a background look failed: " + ex.Message); }
                Interlocked.Increment(ref _looks);
                await Task.Delay(100);
            }
        });
        // A stand-in for the online look on a library that is already filled in (it then asks for
        // nothing): slow answers, then a big JSON answer to read and a downloaded picture to decode,
        // on two workers, as the enricher does per game.
        var art = ctx.Library.Games.Select(g => Pages.Games.GameArt.Shelf(g)).Where(p => p is not null).Cast<string>().ToArray();
        string json = "[" + string.Join(",", Enumerable.Range(0, 2000).Select(i => $$"""{"id":{{i}},"name":"Game {{i}}","summary":"{{new string('x', 80)}}","genres":[1,2,3]}""")) + "]";
        for (int w = 0; w < 2; w++)
        {
            int first = w;
            _ = Task.Run(async () =>
            {
                int n = first;
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(150, stop); // the service answering slowly
                        using (var doc = System.Text.Json.JsonDocument.Parse(json)) _ = doc.RootElement.GetArrayLength();
                        if (art.Length > 0)
                        {
                            using var stream = File.OpenRead(art[n++ % art.Length]);
                            using var picture = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 1920);
                        }
                        Interlocked.Increment(ref _standIns);
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception) { /* a picture that cannot be read: the next one */ }
                }
            });
        }
    }


    /// <summary>
    /// Out of full screen, then 3840 x 2160 physical pixels from the main display's corner, past
    /// its edge (Windows would clamp a normal resize to the desktop).
    /// </summary>
    public static async Task MakeFourK(Window window, Serilog.ILogger log)
    {
        window.WindowState = WindowState.Normal;
        await Task.Delay(300);
        var origin = window.Screens.Primary?.Bounds.Position ?? new PixelPoint(0, 0);
        if (window.TryGetPlatformHandle()?.Handle is { } hwnd && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            bool ok = Couch.Platform.Windows.Desktop.WindowBounds.Force(hwnd, origin.X, origin.Y, 3840, 2160);
            await Task.Delay(500);
            var (w, h) = Couch.Platform.Windows.Desktop.WindowBounds.Size(hwnd);
            log.Line($"profile: window forced to 3840 x 2160 ({(ok ? "ok" : "refused")}); now {w} x {h}");
        }
        await Task.Delay(500);
    }

    /// <summary>3840 x 2160 physical pixels far outside every screen (--profile-offscreen).</summary>
    public static async Task MakeOffScreen(Window window, Serilog.ILogger log)
    {
        await Task.Delay(300);
        if (window.TryGetPlatformHandle()?.Handle is { } hwnd && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            bool ok = Couch.Platform.Windows.Desktop.WindowBounds.Force(hwnd, -32000, -32000, 3840, 2160);
            await Task.Delay(500);
            var (w, h) = Couch.Platform.Windows.Desktop.WindowBounds.Size(hwnd);
            log.Line($"profile: window off-screen at 3840 x 2160 ({(ok ? "ok" : "refused")}); now {w} x {h}");
        }
        await Task.Delay(500);
    }

    // ---- recording ----

    public async Task Run()
    {
        var log = _host.Log;
        var results = new List<ProfileResult>();
        var header = new StringBuilder();
        try
        {
            StartMeters();
            var stallWatch = new Thread(WatchStalls) { IsBackground = true, Name = "profile stall watch" };
            stallWatch.Start();
            await Task.Delay(2500); // the first page, its art, the library load
            var top = TopLevel.GetTopLevel(_host.Frame)!;
            var px = new PixelSize((int)Math.Round(top.Bounds.Width * top.RenderScaling), (int)Math.Round(top.Bounds.Height * top.RenderScaling));
            header.AppendLine(Inv($"Maru navigation profile, {DateTime.Now:yyyy-MM-dd HH:mm}, {(_fourK ? "4K" : "screen")} window {px.Width} x {px.Height} physical px, render scaling {top.RenderScaling:0.##}"));
            header.AppendLine(Inv($"GC: server {System.Runtime.GCSettings.IsServerGC}, latency {System.Runtime.GCSettings.LatencyMode}; settings: {Design.ShellPerformance.Describe()}"));
            header.AppendLine(Inv($"Skia GPU resource budget: {(Program.Skia.MaxGpuResourceSizeBytes ?? -1) / 1048576.0:0.0} MB (default {new SkiaOptions().MaxGpuResourceSizeBytes / 1048576.0:0.0} MB)"));
            header.AppendLine("instruments: " + string.Join(", ", _instruments.Where(i => i.StartsWith("Avalonia", StringComparison.Ordinal)).Order()));
            if (_background)
            {
                header.AppendLine("background: a games look (with its online look) and a films look back to back, and a stand-in online look on two workers, through every sequence");
                StartBackground();
                await Task.Delay(1500); // under way before the first sequence
            }
            log.Line("profile: " + header.ToString().Trim().Replace(Environment.NewLine, " | "));

            var soakClock = Stopwatch.StartNew();
            for (int round = 1; ; round++)
            {
                results.Clear();
                foreach (var (name, setup, run) in All())
                {
                    if (_only is not null && !_only.Contains(name) && !(_only.Contains("visits") && name.Contains("-visit-"))) continue;
                    await setup();
                    var result = await Record(name, run);
                    results.Add(result);
                    log.Line($"profile: {name}: {result.Frames}; stalls>8ms {result.Stalls.Count}, worst {(result.Stalls.Count > 0 ? result.Stalls.Max(s => s.Ms) : 0):0.0} ms");
                    // A soak says which sequence the managed heap grows in (after its full collection).
                    if (_soakMinutes > 0) log.Line(Inv($"profile: {name}: managed after a full collection {GC.GetTotalMemory(forceFullCollection: true) / 1048576.0:0.0} MB"));
                }
                if (_soakMinutes <= 0) break;
                // A minute at rest on Home between rounds, as a person who stops to choose.
                await GoHome();
                await Task.Delay(TimeSpan.FromSeconds(60));
                var row = SoakRow(round, soakClock.Elapsed, results);
                _soak.Add(row);
                log.Line("profile: soak " + row.Text);
                if (soakClock.Elapsed.TotalMinutes >= _soakMinutes) break;
            }
        }
        catch (Exception ex)
        {
            header.AppendLine("profile failed: " + ex);
            log.Warn("profile: failed: " + ex);
        }
        finally
        {
            _stop = true;
            _backgroundStop?.Cancel();
            _listener?.Dispose();
            _allocations.Dispose();
            _pad.State = ScriptedGamepad.Idle;
        }
        foreach (var note in _notes) header.AppendLine(note);
        string text = header + Report(results) + SoakReport();
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, text);
        // The same numbers for scripts/profile-nav.ps1, which compares them with docs/perf/budgets.json.
        File.WriteAllText(Path.ChangeExtension(_file, ".json"), Json(results, _fourK, header.ToString()));
        if (_soak.Count > 0)
            File.WriteAllText(Path.ChangeExtension(_file, ".soak.json"), System.Text.Json.JsonSerializer.Serialize(_soak, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.Write(text);
        _host.Window.Close();
    }

    private async Task<ProfileResult> Record(string name, Func<Task> run)
    {
        var top = TopLevel.GetTopLevel(_host.Frame)!;
        while (_meters.TryDequeue(out _)) { }
        while (_stalls.TryDequeue(out _)) { }
        _frames.Clear();
        _moveTimes.Clear();
        _pressWaits.Clear();
        _moves = 0;
        var paused = GC.GetTotalPauseDuration();
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long bytes = GC.GetTotalAllocatedBytes(precise: false);
        int decodes = DecodeCount(), blurs = BlurCount();
        int looks = Volatile.Read(ref _looks) + Volatile.Read(ref _standIns);
        _sequenceStart = Stopwatch.GetTimestamp();
        _lastFrame = 0;
        _allocations.TakeTop(0);
        string focusBefore = FocusNow();
        _recording = true;
        _allocations.Recording = true;
        StartTrace(name);
        top.RequestAnimationFrame(OnFrame);
        await run();
        _recording = false;
        _allocations.Recording = false;
        EndTrace();
        await Task.Delay(50);
        double seconds = Stopwatch.GetElapsedTime(_sequenceStart).TotalSeconds;
        var measured = _meters.ToArray();
        var meters = measured.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => FrameStats.Of(g.Select(m => m.Ms)));
        // A frame is a tick in which the compositor drew something; ticks with nothing to draw
        // (the page at rest between presses) run at the idle timer's own cadence and are left out.
        var draws = measured.Where(m => m.Name == "avalonia.comp.render.time").Select(m => m.At).Order().ToArray();
        var drawn = _frames.Where(f => HasDraw(draws, f.Start, f.End)).Select(Ms).ToList();
        var stalls = _stalls.ToArray().Select(s => (Stopwatch.GetElapsedTime(_sequenceStart, s.At).TotalMilliseconds, s.Ms)).ToList();
        double privateMb;
        using (var me = Process.GetCurrentProcess()) privateMb = me.PrivateMemorySize64 / 1048576.0;
        return new ProfileResult(name, FrameStats.Of(drawn), FrameStats.Of(_frames.Select(Ms)), stalls, meters, _moves, FrameStats.Of(_moveTimes), FrameStats.Of(_pressWaits),
            GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2,
            GC.GetTotalAllocatedBytes(precise: false) - bytes, DecodeCount() - decodes, BlurCount() - blurs, seconds, _allocations.TakeTop(6),
            privateMb, ArtKeptMb(), Volatile.Read(ref _looks) + Volatile.Read(ref _standIns) - looks, $"{focusBefore} -> {FocusNow()}",
            string.Join(", ", measured.Where(m => m.Name == "avalonia.comp.render.time" && m.Ms > 8).Select(m => Inv($"{Stopwatch.GetElapsedTime(_sequenceStart, m.At).TotalMilliseconds:0}: {m.Ms:0.0}"))),
            (GC.GetTotalPauseDuration() - paused).TotalMilliseconds)
        {
            DrawsPerTenth = string.Join(' ', draws.GroupBy(at => (int)(Stopwatch.GetElapsedTime(_sequenceStart, at).TotalMilliseconds / 100)).ToDictionary(g => g.Key, g => g.Count()) is var per && per.Count > 0
                ? Enumerable.Range(0, per.Keys.Max() + 1).Select(i => per.GetValueOrDefault(i)) : []),
        };
    }

    /// <summary>Where the focus is (the page, the control and its tag), so a report shows a sequence that moved nothing.</summary>
    private string FocusNow()
    {
        var page = _host.Frame.CurrentPage;
        var focused = page is null ? null : FocusController.Focused(page) as Control;
        if (focused is not null) return $"{page?.GetType().Name ?? "no page"}: {focused.GetType().Name}{(focused.Tag is string tag ? " " + tag : "")}";
        // Not on the page: where Avalonia's focus is instead (an overlay, a page left behind, nowhere).
        var elsewhere = TopLevel.GetTopLevel(_host.Frame)?.FocusManager?.GetFocusedElement() as Visual;
        string where = elsewhere is null ? "none" : $"{elsewhere.GetType().Name} ({(TopLevel.GetTopLevel(elsewhere) is null ? "detached" : string.Join(" < ", elsewhere.GetVisualAncestors().Take(4).Select(v => v.GetType().Name)))})";
        return $"{page?.GetType().Name ?? "no page"}: nothing focused (the window's focus: {where})";
    }

    private static double Ms((long Start, long End) f) => Stopwatch.GetElapsedTime(f.Start, f.End).TotalMilliseconds;

    /// <summary>Whether a draw finished between two ticks (the draws are in order).</summary>
    private static bool HasDraw(long[] draws, long start, long end)
    {
        int i = Array.BinarySearch(draws, start);
        if (i < 0) i = ~i;
        return i < draws.Length && draws[i] <= end;
    }

    private void OnFrame(TimeSpan _)
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastFrame != 0) _frames.Add((_lastFrame, now));
        _lastFrame = now;
        TraceFrame();
        if (_recording) TopLevel.GetTopLevel(_host.Frame)?.RequestAnimationFrame(OnFrame);
    }

    /// <summary>The decoded games pictures the cache keeps, in MB (-1 for a build whose cache does not say: read by name so older builds profile too).</summary>
    private double ArtKeptMb()
    {
        var images = Pages.Home.HomeRoutes.For(_host).Images;
        return images.GetType().GetProperty("BytesKept")?.GetValue(images) is long bytes ? Math.Round(bytes / 1048576.0, 1) : -1;
    }

    private static int BlurCount() => Design.Glass.BlurCache.Shared.Made + Design.Glass.BlurCache.Shared.FromDisk;

    private int DecodeCount() =>
        (Pages.Media.MediaShell.Current?.Artwork.Decodes ?? 0) + Pages.Games.ArtworkImages.Decodes;

    private void StartMeters()
    {
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                _instruments.Add($"{instrument.Meter.Name}/{instrument.Name} ({instrument.GetType().Name})");
                if (instrument.Meter.Name.StartsWith("Avalonia", StringComparison.Ordinal) && instrument.Name.EndsWith(".time", StringComparison.Ordinal))
                    l.EnableMeasurementEvents(instrument);
            },
        };
        _listener.SetMeasurementEventCallback<double>((i, v, _, _) => { if (_recording) _meters.Enqueue((i.Name, v, Stopwatch.GetTimestamp())); });
        _listener.SetMeasurementEventCallback<float>((i, v, _, _) => { if (_recording) _meters.Enqueue((i.Name, v, Stopwatch.GetTimestamp())); });
        _listener.SetMeasurementEventCallback<long>((i, v, _, _) => { if (_recording) _meters.Enqueue((i.Name, v, Stopwatch.GetTimestamp())); });
        _listener.Start();
    }

    private volatile bool _stop;
    private readonly ConcurrentBag<string> _instruments = [];

    /// <summary>
    /// How long the interface thread takes to get to a job of the highest priority: a wait over
    /// 8 ms means one piece of work held the thread that long (a stall).
    /// </summary>
    private void WatchStalls()
    {
        while (!_stop)
        {
            long asked = Stopwatch.GetTimestamp();
            try { Dispatcher.UIThread.Invoke(() => { }, DispatcherPriority.Send); }
            catch (Exception) { return; }
            double ms = Stopwatch.GetElapsedTime(asked).TotalMilliseconds;
            if (_recording && ms > 8) _stalls.Enqueue((asked, ms));
            Thread.Sleep(1);
        }
    }

    // ---- the soak (--profile-soak) ----

    internal sealed record SoakSample(int Round, double Minutes, double PrivateMb, double WorkingSetMb, double ManagedAfterGcMb,
        double GamesArtKeptMb, double FilmsArtKeptMb, double TrickplayDiskMb, int Handles, int Threads, int Gen2, int Games, int Films,
        double WorstStallMs, double RoundAllocatedMb)
    {
        public string Text => Inv($"round {Round} at {Minutes:0.0} min: private {PrivateMb:0} MB, working set {WorkingSetMb:0} MB, managed after a full collection {ManagedAfterGcMb:0.0} MB, games pictures {GamesArtKeptMb:0} MB, film pictures {FilmsArtKeptMb:0} MB, trickplay on disk {TrickplayDiskMb:0.0} MB, {Handles} handles, {Threads} threads, gen 2 {Gen2}, worst stall {WorstStallMs:0} ms, {RoundAllocatedMb:0} MB allocated");
    }

    private readonly List<SoakSample> _soak = [];

    private SoakSample SoakRow(int round, TimeSpan elapsed, List<ProfileResult> results)
    {
        double managed = GC.GetTotalMemory(forceFullCollection: true) / 1048576.0;
        double privateMb, workingMb;
        int handles, threads;
        using (var me = Process.GetCurrentProcess())
        {
            privateMb = me.PrivateMemorySize64 / 1048576.0;
            workingMb = me.WorkingSet64 / 1048576.0;
            handles = me.HandleCount;
            threads = me.Threads.Count;
        }
        var media = Pages.Media.MediaShell.Current;
        double trickplay = 0;
        try { trickplay = (media?.Trickplay?.Cache.Entries().Sum(e => e.Bytes) ?? 0) / 1048576.0; } catch (IOException) { }
        return new SoakSample(round, Math.Round(elapsed.TotalMinutes, 2), Math.Round(privateMb, 1), Math.Round(workingMb, 1), Math.Round(managed, 1),
            ArtKeptMb(), Math.Round((media?.Artwork.BytesKept ?? 0) / 1048576.0, 1), Math.Round(trickplay, 1), handles, threads, GC.CollectionCount(2),
            Pages.Home.HomeRoutes.For(_host).Library.Games.Count, media?.Library.Films().Count ?? 0,
            Math.Round(results.Count == 0 ? 0 : results.Max(r => r.Stalls.Count > 0 ? r.Stalls.Max(x => x.Ms) : 0), 1),
            Math.Round(results.Sum(r => r.AllocatedBytes) / 1048576.0, 1));
    }

    private string SoakReport()
    {
        if (_soak.Count == 0) return "";
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine(Inv($"## Soak: {_soak.Count} rounds in {_soak[^1].Minutes:0.0} min ({_soak[^1].Games} games, {_soak[^1].Films} films)"));
        sb.AppendLine();
        sb.AppendLine("| round | min | private MB | working set MB | managed after GC MB | games pictures MB | film pictures MB | trickplay disk MB | handles | threads | gen 2 | worst stall ms | MB allocated |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var r in _soak)
            sb.AppendLine(Inv($"| {r.Round} | {r.Minutes:0.0} | {r.PrivateMb:0} | {r.WorkingSetMb:0} | {r.ManagedAfterGcMb:0.0} | {r.GamesArtKeptMb:0} | {r.FilmsArtKeptMb:0} | {r.TrickplayDiskMb:0.0} | {r.Handles} | {r.Threads} | {r.Gen2} | {r.WorstStallMs:0} | {r.RoundAllocatedMb:0} |"));
        if (_soak.Count >= 3)
        {
            // Growth from the second round on (the first fills the caches), per hour, least squares.
            var tail = _soak.Skip(1).ToList();
            sb.AppendLine();
            sb.AppendLine(Inv($"growth from round 2 (MB per hour): private {Slope(tail, r => r.PrivateMb):0.0}, managed after GC {Slope(tail, r => r.ManagedAfterGcMb):0.0}, handles {Slope(tail, r => r.Handles):0.0} per hour"));
        }
        return sb.ToString();
    }

    private static double Slope(List<SoakSample> rows, Func<SoakSample, double> y)
    {
        double mx = rows.Average(r => r.Minutes), my = rows.Average(y), num = 0, den = 0;
        foreach (var r in rows) { num += (r.Minutes - mx) * (y(r) - my); den += (r.Minutes - mx) * (r.Minutes - mx); }
        return den > 0 ? num / den * 60 : 0;
    }

    // ---- the report ----

    private static string Report(List<ProfileResult> results)
    {
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine("| sequence | frames | p50 | p95 | p99 | max | >16.7 | dropped@60 | stalls>8 | >50 | worst stall | moves | move p95 | GC 0/1/2 | MB alloc | decodes | blurs | private MB | art kept MB | background jobs |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var r in results)
        {
            double worst = r.Stalls.Count > 0 ? r.Stalls.Max(s => s.Ms) : 0;
            sb.AppendLine(Inv($"| {r.Name} | {r.Frames.Count} | {r.Frames.P50:0.0} | {r.Frames.P95:0.0} | {r.Frames.P99:0.0} | {r.Frames.Max:0.0} | {r.Frames.OverBudget} | {r.Frames.Dropped} | {r.Stalls.Count} | {r.Stalls.Count(s => s.Ms > 50)} | {worst:0.0} | {r.Moves} | {r.MoveTime.P95:0.0} | {r.Gen0}/{r.Gen1}/{r.Gen2} | {r.AllocatedBytes / 1048576.0:0.0} | {r.Decodes} | {r.Blurs} | {r.PrivateMb:0} | {r.ArtKeptMb:0.0} | {r.BackgroundLooks} |"));
        }
        sb.AppendLine();
        foreach (var r in results)
        {
            sb.AppendLine(Inv($"## {r.Name} ({r.Seconds:0.0} s)"));
            sb.AppendLine("frame interval (frames that drew): " + r.Frames);
            sb.AppendLine("all ticks (with idle ones):     " + r.Ticks);
            sb.AppendLine("move handling:  " + r.MoveTime);
            sb.AppendLine("press to action: " + r.PressWait);
            if (r.Focus.Length > 0) sb.AppendLine("focus:          " + r.Focus);
            sb.AppendLine("allocated most: " + r.TopAllocations);
            foreach (var (meter, stats) in r.Meters.OrderBy(m => m.Key))
                sb.AppendLine(Inv($"{meter,-28} {stats}; total {stats.Mean * stats.Count:0} ms"));
            if (r.Stalls.Count > 0)
                sb.AppendLine("stalls (at ms: length ms): " + string.Join(", ", r.Stalls.Select(s => Inv($"{s.At:0}: {s.Ms:0.0}"))));
            sb.AppendLine(Inv($"collections paused everything for {r.GcPauseMs:0.0} ms in all"));
            if (r.SlowDraws.Length > 0) sb.AppendLine("slow draws (ended at ms: length ms): " + r.SlowDraws);
            if (r.DrawsPerTenth.Length > 0) sb.AppendLine("frames drawn in each tenth of a second: " + r.DrawsPerTenth);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>The report's table as JSON: one object per sequence, milliseconds and counts.</summary>
    private string Json(List<ProfileResult> results, bool fourK, string header)
    {
        var doc = new
        {
            date = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            window = fourK ? "4K" : "screen",
            background = _background,
            header = header.Trim(),
            sequences = results.Select(r => new
            {
                name = r.Name,
                frames = r.Frames.Count,
                p50 = Math.Round(r.Frames.P50, 2),
                p95 = Math.Round(r.Frames.P95, 2),
                p99 = Math.Round(r.Frames.P99, 2),
                max = Math.Round(r.Frames.Max, 2),
                over16 = r.Frames.OverBudget,
                dropped60 = r.Frames.Dropped,
                stalls8 = r.Stalls.Count,
                stalls50 = r.Stalls.Count(s => s.Ms > 50),
                worstStall = Math.Round(r.Stalls.Count > 0 ? r.Stalls.Max(s => s.Ms) : 0, 2),
                moves = r.Moves,
                moveP95 = Math.Round(r.MoveTime.P95, 2),
                pressWaitP50 = Math.Round(r.PressWait.P50, 2),
                pressWaitP95 = Math.Round(r.PressWait.P95, 2),
                gen0 = r.Gen0, gen1 = r.Gen1, gen2 = r.Gen2,
                mbAllocated = Math.Round(r.AllocatedBytes / 1048576.0, 2),
                decodes = r.Decodes,
                blurs = r.Blurs,
                seconds = Math.Round(r.Seconds, 2),
                privateMb = Math.Round(r.PrivateMb, 1),
                artKeptMb = r.ArtKeptMb,
                backgroundJobs = r.BackgroundLooks,
            }),
        };
        return System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}

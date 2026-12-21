using Avalonia.Threading;
using Couch.Core.Design;
using Couch.Shell.Host;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// A pick on the TV's Ondol opens the moment Maru's window does, not after Home's first frame
/// (ShellStartup.AfterWindowOpened): what waits for a step runs once, when it is reached, or at once
/// when it already was.
/// </summary>
public class PickBeforeHomeTests
{
    [Fact]
    public void Work_for_the_window_opening_runs_once_when_it_opens_before_the_first_frame() => Headless.Run(() =>
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timeline = new StartupTimeline(() => clock.Elapsed);
        var ran = new List<string>();
        ShellStartup.After(timeline, ShellStartup.WindowOpened, () => ran.Add("pick"), DispatcherPriority.Normal);
        ShellStartup.After(timeline, StartupTimeline.FirstFrame, () => ran.Add("after first frame"), DispatcherPriority.Background);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(ran); // nothing yet: the window has not opened

        timeline.Mark(ShellStartup.WindowOpened);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["pick"], ran); // before Home's first frame

        timeline.Mark(StartupTimeline.FirstFrame);
        timeline.Mark(ShellStartup.WindowOpened); // marked twice: still once
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["pick", "after first frame"], ran);

        // A shell that is already open (a pick while Maru runs): at once.
        ShellStartup.After(timeline, ShellStartup.WindowOpened, () => ran.Add("second pick"), DispatcherPriority.Normal);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("second pick", ran[^1]);
    });

    [Fact]
    public void A_crossing_from_ondol_is_one_line_written_when_the_film_is_on_screen_once()
    {
        var at = TimeSpan.Zero;
        var timeline = new StartupTimeline(() => at);
        Assert.Null(ShellStartup.TripLine(timeline, ShellStartup.FilmOnScreen)); // a film from Home, no pick: not a crossing
        at = TimeSpan.FromMilliseconds(4610); timeline.Mark(ShellStartup.WindowOpened);
        at = TimeSpan.FromMilliseconds(4620); Assert.Null(ShellStartup.TripLine(timeline, ShellStartup.PickOpened));
        at = TimeSpan.FromMilliseconds(4790); timeline.Mark(StartupTimeline.FirstFrame);
        at = TimeSpan.FromMilliseconds(5300);
        Assert.Equal("trip: window opened 4610 ms, first frame 4790 ms, pick opened 4620 ms, film on screen 5300 ms (from Maru's start, which is the pick)",
            ShellStartup.TripLine(timeline, ShellStartup.FilmOnScreen));
        Assert.Null(ShellStartup.TripLine(timeline, ShellStartup.FilmOnScreen)); // the next film: no second line
        Assert.Null(ShellStartup.TripLine(timeline, ShellStartup.GameInFront));
    }

    [Fact]
    public void A_pick_into_a_maru_already_open_is_timed_from_the_pick()
    {
        var at = TimeSpan.FromMilliseconds(2000);
        var timeline = new StartupTimeline(() => at);
        timeline.Mark(ShellStartup.WindowOpened);
        timeline.Mark(StartupTimeline.FirstFrame);
        at = TimeSpan.FromHours(3); // hours later, Ondol picks a film while Maru is open
        Assert.Null(ShellStartup.TripLine(timeline, ShellStartup.PickOpened));
        at += TimeSpan.FromMilliseconds(850);
        Assert.Equal("trip (warm): film on screen 850 ms after the pick opened (Maru was already open)", ShellStartup.TripLine(timeline, ShellStartup.FilmOnScreen));
    }
}

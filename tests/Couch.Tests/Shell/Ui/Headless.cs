using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The shell's real pages, laid out without a screen (Avalonia's headless platform), so focus
/// movement can be tested on the actual controls. One session for the whole test run; every
/// call runs on its UI thread.
/// </summary>
public static class Headless
{
    /// <summary>
    /// Scrolls land at once in every headless test: the glide runs on real time, so with it on a
    /// test would see a row still on its way (where focus goes next can depend on where a row is).
    /// Tests check where things land; the motion itself is tested in Core (ScrollFollower).
    /// </summary>
    public static AppBuilder BuildAvaloniaApp()
    {
        Couch.Shell.Host.FocusScroller.Animate = false;
        return AppBuilder.Configure<Couch.Shell.App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            .ConfigureFonts(Couch.Shell.Design.CouchFonts.Register);
    }

    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(Headless)));

    /// <summary>How many times a test is handed to the session when its application could not be made (see <see cref="Run{T}"/>).</summary>
    public const int SetupAttempts = 5;

    public static void Run(Action action) => Run<object?>(() =>
    {
        action();
        return null;
    });

    /// <summary>
    /// Runs the test on the session's interface thread, in an application of its own (Avalonia's
    /// per-test isolation). Making that application clears the process-wide Dispatcher.UIThread
    /// and makes a new one on the session thread; a thread that reads Dispatcher.UIThread in
    /// that moment (a decode finishing from an earlier test, a test class running alongside)
    /// claims it for itself, and the setup throws ("a different thread owns it", "dispatcher
    /// loop") before the test has run a line. It is rare and lands on whichever test is starting
    /// (seen on TvStandardsTests details, high-contrast with three suites on a loaded PC; a
    /// once-off failure of film, high-contrast fits it). Only that case is dispatched again:
    /// a test that started and then failed still fails.
    /// </summary>
    public static T Run<T>(Func<T> func)
    {
        for (int attempt = 1; ; attempt++)
        {
            bool started = false;
            try
            {
                return Session.Value.Dispatch(() =>
                {
                    started = true;
                    // The setup worked, so the dispatcher is the session's; say so plainly if it ever is not.
                    if (!Dispatcher.UIThread.CheckAccess())
                        throw new InvalidOperationException("Dispatcher.UIThread belongs to another thread: something read it off the interface thread while this test's application was made.");
                    // Whether a controller is connected is one value for the whole program. A test that ran
                    // before this one may have left "none", which hides every button hint.
                    Couch.Shell.Design.Controls.CouchHintBar.ShowWithoutPads = false;
                    Couch.Shell.Design.Controls.CouchHintBar.PadConnected = true;
                    return func();
                }, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception) when (!started && attempt < SetupAttempts)
            {
                // The application was not made; nothing of the test ran. Make it again.
            }
        }
    }

    /// <summary>Shows the control in a window of this size (design pixels times the scale) and lays it out.</summary>
    public static Window Show(Control content, double width = 1920, double height = 1080)
    {
        var w = new Window { Width = width, Height = height, Content = content };
        w.Show();
        Settle();
        return w;
    }

    /// <summary>Runs queued work and layout, as a frame would.</summary>
    public static void Settle()
    {
        for (int i = 0; i < 90; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    /// <summary>
    /// Settles until it is so, however slow the PC is just then; false when it never was. The limit only
    /// ends a test that would fail anyway: a wait of a fixed second failed whenever the PC was busy.
    /// </summary>
    public static bool Until(Func<bool> done, int seconds = 30)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) return false;
            Thread.Sleep(5);
            Settle();
        }
        return true;
    }
}

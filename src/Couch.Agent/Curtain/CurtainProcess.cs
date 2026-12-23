using System.Diagnostics;
using System.Runtime.Versioning;
using Couch.Core.Logging;
using Couch.Core.Session;
using Serilog;

namespace Couch.Agent.Curtain;

/// <summary>
/// ICurtain for the session: drives the loading-screen process through its marker files.
/// A port of Test-Curtain, Start-Splash, Stop-Splash and Stop-Curtain. Only used with --live.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class CurtainProcess(SessionFiles files, ILogger log, bool deskSimulation = false) : ICurtain
{
    public static readonly string SignalName = Couch.Core.TestInstance.Isolate(Couch.Core.Brand.CurtainSignal);

    public static bool Running()
    {
        if (EventWaitHandle.TryOpenExisting(SignalName, out var h)) { h.Dispose(); return true; }
        return false;
    }

    /// <summary>Held by a loading screen waiting ready (KeepLoadingScreenReady, `curtain --standby`).</summary>
    public static readonly string StandbyName = Couch.Core.TestInstance.Isolate(Couch.Core.Brand.CurtainSignal + ".standby");

    /// <summary>Set to wake the waiting loading screen: couch mode is starting.</summary>
    public static readonly string WakeName = Couch.Core.TestInstance.Isolate(Couch.Core.Brand.CurtainSignal + ".wake");

    /// <summary>Set to end the waiting loading screen unused (an update is about to swap the program's files).</summary>
    public static readonly string QuitName = Couch.Core.TestInstance.Isolate(Couch.Core.Brand.CurtainSignal + ".quit");

    /// <summary>
    /// Ends a loading screen waiting ready, and waits up to 2 s for it to be gone: an update must
    /// not find maru-agent.exe in use. Says what happened, for the log.
    /// </summary>
    public static string StopStandby()
    {
        if (!StandingBy()) return "no loading screen waiting ready";
        if (EventWaitHandle.TryOpenExisting(QuitName, out var quit)) using (quit) quit.Set();
        var clock = Stopwatch.StartNew();
        while (StandingBy())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(2)) return "asked the loading screen waiting ready to end; still there after 2 s";
            Thread.Sleep(20);
        }
        return $"the loading screen waiting ready ended in {clock.ElapsedMilliseconds} ms";
    }

    public static bool StandingBy()
    {
        if (EventWaitHandle.TryOpenExisting(StandbyName, out var h)) { h.Dispose(); return true; }
        return false;
    }

    /// <summary>
    /// Starts a loading screen that waits ready (unseen, idle) unless one runs or waits already.
    /// Called when the TV's Ondol asks for its shelf; the agent's own process id goes along, so it
    /// ends with this agent (an update never finds it holding the program's files).
    /// </summary>
    public static void StartStandby(ILogger log)
    {
        try
        {
            if (Running() || StandingBy()) return;
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"curtain --standby {Environment.ProcessId}") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
            log.Line("loading screen: one waits ready while the TV shows its home screen (KeepLoadingScreenReady)");
        }
        catch (Exception ex) { log.Line("loading screen: could not start one to wait ready: " + ex.Message); }
    }

    /// <summary>Wakes a waiting loading screen; true once it runs (it then reads the marker files as a fresh one would).</summary>
    private static bool WakeStandby()
    {
        if (!StandingBy() || !EventWaitHandle.TryOpenExisting(WakeName, out var wake)) return false;
        using (wake) wake.Set();
        for (int i = 0; i < 15; i++)
        {
            if (Running()) return true;
            Thread.Sleep(20);
        }
        return Running();
    }

    public void Show(string text)
    {
        Begin(text);
        WaitShown();
    }

    /// <summary>Changes the words of the loading screen already up; the line under them follows on a second line of the marker.</summary>
    public void Ask(string question, string detail)
    {
        for (int i = 0; ; i++)
        {
            try { File.WriteAllText(files.SplashMarker, detail.Length == 0 ? question : question + "\n" + detail); return; }
            // The loading screen reads the file several times a second and may have it open.
            catch (IOException) when (i < 10) { Thread.Sleep(15); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Line("loading screen error: " + ex.Message); return; }
        }
    }

    private DateTime _begun;

    public void Begin(string text)
    {
        _begun = DateTime.UtcNow;
        try
        {
            Directory.CreateDirectory(files.Directory);
            File.WriteAllText(files.SplashMarker, text);
            bool running = Running();
            if (running && !File.Exists(files.CurtainRun))
            {
                // The last session's, told to end and still closing (couch mode asked again right after
                // leaving): it will not stay, so it is waited out and a new one started. Counted as
                // running, it closed moments later and the whole new session had no loading screen.
                var clock = Stopwatch.StartNew();
                running = !Couch.Core.Curtain.CurtainEnding.WaitGone(Running, () => Thread.Sleep(10), 200);
                log.Line($"loading screen: the last session's was still closing; {(running ? "still there" : "gone")} after {clock.ElapsedMilliseconds} ms");
            }
            if (!running)
            {
                File.Delete(files.SplashShown);
                File.WriteAllText(files.CurtainRun, "1");
                // One waiting ready comes up at once; if none answers within 300 ms, start one as before.
                if (!deskSimulation && WakeStandby()) log.Line("loading screen: the one waiting ready was woken");
                else Process.Start(new ProcessStartInfo(Environment.ProcessPath!, deskSimulation ? "curtain " + Couch.Core.Session.DeskSimulation.Flag : "curtain") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
            }
        }
        catch (Exception ex) { log.Line("loading screen error: " + ex.Message); }
    }

    public void WaitShown()
    {
        try
        {
            var deadline = _begun.AddSeconds(8);
            while (!File.Exists(files.SplashShown) && DateTime.UtcNow < deadline) Thread.Sleep(50);
            if (!File.Exists(files.SplashShown)) log.Line("loading screen did not appear in time; continuing without it");
            else
            {
                log.Line($"loading screen: on screen {(DateTime.UtcNow - _begun).TotalMilliseconds:0} ms after it was asked for");
                Thread.Sleep(250);
            }
        }
        catch (Exception ex) { log.Line("loading screen error: " + ex.Message); }
    }

    /// <summary>The game's art goes in splash.art (its wording, frosted art, logo); the curtain draws it while that wording shows.</summary>
    public void ShowForGame(string text, string? artFile, string? logoFile)
    {
        try
        {
            Directory.CreateDirectory(files.Directory);
            File.WriteAllLines(files.SplashArt, [text, artFile ?? "", logoFile ?? ""]);
        }
        catch (Exception ex) { log.Line("loading screen: could not hand over the game's art: " + ex.Message); }
        Show(text);
    }

    public void Hide()
    {
        try { File.Delete(files.SplashMarker); } catch { }
    }

    public void End()
    {
        try { File.Delete(files.SplashMarker); } catch { }
        try { File.Delete(files.SplashArt); } catch { }
        try { File.Delete(files.CurtainRun); } catch { }
    }

    public void AudioChanged()
    {
        try { File.WriteAllText(files.AudioMarker, DateTime.UtcNow.Ticks.ToString()); } catch { }
    }
}

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Couch.Core.Audio;
using Couch.Core.Audio.Surround;
using Couch.Core.IO;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Core.WebApps;
using Couch.Library.Windows;
using Couch.Platform.Windows;
using Couch.Platform.Windows.Audio;
using Couch.Platform.Windows.Audio.Surround;
using Couch.Shell.Pages.Settings;

namespace Couch.Shell.Host;

/// <summary>
/// Spotify on every speaker, in the shell (Core MusicSpread; setting SurroundMusic), and the YouTube
/// tile's sound (setting SurroundAiSplit), both with the voices in the centre while SurroundAiSplit
/// is on: looks every two seconds on a worker, and lets go at once when a game or a web app starts or
/// a film opens. While YouTube's sound goes through the speakers, its picture is held back as long
/// as the sound is late (Core TvPage.PictureHoldScript).
/// </summary>
internal static class MusicSpreadHost
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    /// <summary>The hold is said again this often: a page that reloaded starts at none.</summary>
    private static readonly TimeSpan HoldAgain = TimeSpan.FromSeconds(10);

    private static MusicSpread? _spread, _youTube;
    private static Timer? _timer;
    private static volatile bool _split;
    private static int _held = -1;
    private static DateTime _heldAt;

    public static void Start(ShellHost host, Func<MusicSpreadWhere> where, Func<MusicSpreadWhere> youTubeWhere)
    {
        if (_spread is not null || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        var log = host.Log;
        var store = SettingsRoutes.For(host).Store;
        string data = WindowsAppPaths.Create().DataDirectory;
        var devices = new WindowsAppSoundDevices(log);
        var route = new AppSoundRoute("Spotify", devices, new PhysicalFileSystem(), Path.Combine(data, AppSoundRoute.FileName), log);
        var edge = new AppSoundRoute(AppSoundRoute.EdgeApp, devices, new PhysicalFileSystem(), Path.Combine(data, AppSoundRoute.EdgeFileName), log);
        // Read on the interface thread just before each look: pages and windows are its own.
        MusicSpreadWhere last = default, lastTv = default;
        SurroundSetup? setup = null, tvSetup = null;
        bool Split() => _split;
        var sessions = new WindowsSurroundSessions(log);
        var spread = _spread = new MusicSpread(sessions, route, () => setup, () => last, log, split: Split);
        var youTube = _youTube = new MusicSpread(sessions, edge, () => tvSetup, () => lastTv, log, app: "YouTube", split: Split);
        int looking = 0;
        _timer = new Timer(_ => Dispatcher.UIThread.Post(() =>
        {
            if (Interlocked.Exchange(ref looking, 1) != 0) return; // the last look still starts the speakers
            var now = where();
            var tv = youTubeWhere();
            Task.Run(() =>
            {
                try
                {
                    last = now;
                    lastTv = tv;
                    var s = store.Load();
                    _split = s.SurroundAiSplit;
                    setup = now.InCouch || spread.Running ? SurroundAuto.ForMusic(s) : null;
                    tvSetup = tv.InCouch || youTube.Running ? SurroundAuto.ForYouTube(s) : null;
                    // YouTube first: when it takes the speakers, Spotify (not in front then) has let go already.
                    youTube.Tick();
                    Hold(youTube, s.SurroundLipSyncMs, log);
                    spread.Tick();
                }
                catch (Exception ex) { log.Warn($"music: spreading to all speakers failed: {ex.Message}"); }
                finally { Volatile.Write(ref looking, 0); }
            });
        }, DispatcherPriority.Background), null, Every, Every);
    }

    /// <summary>Holds YouTube's picture back by as much as its sound is late now, through the page's link; none while it plays from the TV.</summary>
    private static void Hold(MusicSpread youTube, int lipSyncMs, Serilog.ILogger log)
    {
        int ms = youTube.Running ? Math.Clamp(lipSyncMs, 0, 2000) + (int)Math.Round(youTube.AddedDelay.TotalMilliseconds) : 0;
        if (!OperatingSystem.IsWindows() || WindowsWebAppHost.Showing is not { } link)
        {
            _held = -1;
            return;
        }
        var now = DateTime.UtcNow;
        if (ms == _held && now - _heldAt < (Kind(_pageSaid) == "holding" || ms == 0 ? HoldAgain : Every)) return;
        string? state = link.Evaluate(TvPage.HoldExpression(ms), TimeSpan.FromSeconds(2));
        if (ms != _held)
            log.Line(ms > 0
                ? $"YouTube: picture held back {ms} ms to match its sound through the speakers (SurroundLipSyncMs {lipSyncMs} + upmix {youTube.AddedDelay.TotalMilliseconds:0}); the page says: {state ?? "no answer"}"
                : $"YouTube: picture no longer held back; the page says: {state ?? "no answer"}");
        else if (Kind(state) != Kind(_pageSaid))
            log.Line($"YouTube: the page's picture hold is now: {state ?? "no answer"} (asked for {ms} ms)");
        _pageSaid = state;
        _held = state is null ? -1 : ms;
        _heldAt = now;
    }

    private static string? _pageSaid;

    /// <summary>What the page is doing without its numbers ("holding", "off", "stopped: ..."), so the log says each change once.</summary>
    private static string? Kind(string? state) => state is null ? null : state.StartsWith("holding", StringComparison.Ordinal) ? "holding" : state;

    /// <summary>Something the shell tells the agent: a game or a web app that starts needs the sound device free before it opens it.</summary>
    public static void Told(IpcMessage message)
    {
        if (message is GameStarted && _spread is { Running: true } spread) Task.Run(() => spread.StopNow("a game or an app starts"));
    }

    /// <summary>A film is about to open its sound: the device is free when this returns.</summary>
    public static void FilmOpens()
    {
        if (_spread is { Running: true } spread) spread.StopNow("a film opens");
        if (_youTube is { Running: true } youTube) youTube.StopNow("a film opens");
    }

    public static void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        _youTube?.Dispose();
        _youTube = null;
        _spread?.Dispose();
        _spread = null;
    }
}

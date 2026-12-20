using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Session;

/// <summary>The supervisor's timings. Tests keep the defaults; the fake clock makes them instant.</summary>
public sealed record WatcherSupervisorOptions
{
    /// <summary>The wait before the first, second and every later restart.</summary>
    public IReadOnlyList<TimeSpan> Backoff { get; init; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    /// <summary>This many failures within <see cref="Window"/> and it stops trying.</summary>
    public int GiveUpAfter { get; init; } = 3;

    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Keeps the tray's controller watcher running. The watcher used to
/// end for good on any exception ("watch: stopped") while the tray icon looked normal. Now a
/// failure is logged with the exception and the watcher is started again after 5 s, then 30 s,
/// then 5 min; after three failures within 10 minutes it stops, logs why, and raises GaveUp so
/// the tray can say so (tooltip and notification). A watcher that returns without being asked
/// to stop counts as a failure too. Run returns when stop is cancelled or it gave up.
/// </summary>
public sealed class WatcherSupervisor(IClock clock, ILogger log, WatcherSupervisorOptions? options = null)
{
    private readonly WatcherSupervisorOptions _o = options ?? new WatcherSupervisorOptions();
    private readonly List<DateTime> _failures = [];
    private int _total;

    /// <summary>Raised once, on the supervisor's thread, with the line that was logged.</summary>
    public event Action<string>? GaveUp;

    /// <summary>Raised before each restart, with the number of the failure and the wait.</summary>
    public event Action<int, TimeSpan>? Restarting;

    /// <summary>True once it has stopped trying.</summary>
    public bool Stopped { get; private set; }

    /// <summary>How many times the watcher has been started (the first start included).</summary>
    public int Starts { get; private set; }

    public void Run(Action<CancellationToken> watch, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            string why;
            Starts++;
            try
            {
                watch(stop);
                if (stop.IsCancellationRequested) return;
                why = "it ended by itself";
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                why = $"{ex.GetType().Name}: {ex.Message}";
                log.Warning(ex, "{Line:l}", "watch: the controller watcher failed: " + why);
            }

            var now = clock.UtcNow;
            _total++;
            _failures.Add(now);
            _failures.RemoveAll(t => now - t > _o.Window);
            if (_failures.Count >= _o.GiveUpAfter)
            {
                Stopped = true;
                string line = $"watch: the controller watcher failed {_failures.Count} times in {_o.Window.TotalMinutes:0} minutes; it is not started again (last: {why}). The tray says so; quit and start {Brand.AppName} again to retry";
                log.Warn(line);
                GaveUp?.Invoke(line);
                return;
            }
            var wait = _o.Backoff[Math.Min(_total - 1, _o.Backoff.Count - 1)];
            log.Warn($"watch: restarting the controller watcher in {Words(wait)} (failure {_failures.Count} of {_o.GiveUpAfter} allowed in {_o.Window.TotalMinutes:0} minutes)");
            Restarting?.Invoke(_total, wait);
            if (!Wait(wait, stop)) return;
            log.Line("watch: starting the controller watcher again");
        }
    }

    /// <summary>Waits in steps of at most a second so a stop is seen quickly. False when stopped.</summary>
    private bool Wait(TimeSpan wait, CancellationToken stop)
    {
        var until = clock.UtcNow + wait;
        while (clock.UtcNow < until)
        {
            if (stop.IsCancellationRequested) return false;
            var left = until - clock.UtcNow;
            clock.Sleep(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1));
        }
        return !stop.IsCancellationRequested;
    }

    private static string Words(TimeSpan t) => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0} min" : $"{t.TotalSeconds:0} s";
}

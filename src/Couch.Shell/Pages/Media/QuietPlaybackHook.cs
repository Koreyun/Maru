using System;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Core.Power;
using Serilog;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// Core's <see cref="QuietPlayback"/> off the UI thread (each change runs powercfg a few times),
/// one step at a time and in order, so a player that opens and closes quickly always ends with
/// the plan put back. <see cref="EndNow"/> waits for the queue, for the shell closing.
/// </summary>
public sealed class QuietPlaybackHook(QuietPlayback quiet, ILogger log)
{
    private readonly object _gate = new();
    private Task _chain = Task.CompletedTask;

    /// <summary>A marker left by a crash puts the plan back (on start).</summary>
    public void Recover() => Queue(quiet.Recover);

    public void Begin(string what) => Queue(() => quiet.Begin(what));

    public void End(string why) => Queue(() => quiet.End(why));

    /// <summary>The shell closes: the plan back before it goes (waits up to 10 s for the queue).</summary>
    public void EndNow(string why)
    {
        Task last;
        lock (_gate) last = _chain;
        try { last.Wait(TimeSpan.FromSeconds(10)); } catch { /* logged where it ran */ }
        try { quiet.End(why); }
        catch (Exception ex) { log.Warn($"quiet playback: {why}: {ex.Message}"); }
    }

    private void Queue(Action step)
    {
        lock (_gate)
            _chain = _chain.ContinueWith(_ =>
            {
                try { step(); }
                catch (Exception ex) { log.Warn($"quiet playback: {ex.Message}"); }
            }, TaskScheduler.Default);
    }
}

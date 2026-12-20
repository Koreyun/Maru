using System.Text.Json;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Core.Power;

/// <summary>
/// The processor's limits in the active Windows power plan, plugged in: its boost mode
/// (PERFBOOSTMODE, 0 = boost off) and its lowest state in percent (PROCTHROTTLEMIN).
/// </summary>
/// <param name="Scheme">The power plan's GUID, so a restore writes the plan that was changed.</param>
public sealed record ProcessorLimits(string Scheme, int BoostMode, int MinPercent)
{
    public override string ToString() => $"plan {Scheme}: boost mode {BoostMode}{(BoostMode == 0 ? " (off)" : "")}, lowest state {MinPercent}%";
}

/// <summary>
/// The processor's limits in Windows' power plan. Only the two limits QuietPlayback lowers are
/// read or written; fan control and the firmware's thermal protection are never touched.
/// </summary>
public interface IProcessorPower
{
    /// <summary>The active plan's limits, or null when they cannot be read.</summary>
    ProcessorLimits? Read();

    /// <summary>Writes the limits into their plan (and applies them when it is the active one). False when Windows said no.</summary>
    bool Apply(ProcessorLimits limits);
}

/// <summary>
/// Quiet playback: while a film or episode plays, the processor may not boost past its base
/// clock and may idle down (the active plan's boost mode off, its lowest state lowered), so the
/// PC runs cooler and its fans slower. This only lowers ceilings inside Windows' own power plan:
/// fans, the BIOS and the processor's own thermal protection are untouched. The plan's own
/// values are saved in quiet-playback.json before anything changes and put back when the player
/// closes, when the shell closes, and on the next start after a crash. Every change is logged
/// with the state before and after. Setting QuietPlayback; off: nothing changes.
/// </summary>
public sealed class QuietPlayback
{
    private readonly Func<CouchSettings> _settings;
    private readonly IProcessorPower _power;
    private readonly IFileSystem _files;
    private readonly string _markerPath;
    private readonly ILogger _log;
    private readonly object _gate = new();

    public QuietPlayback(Func<CouchSettings> settings, IProcessorPower power, IFileSystem files, string markerPath, ILogger log)
    {
        _settings = settings;
        _power = power;
        _files = files;
        _markerPath = markerPath;
        _log = log;
    }

    /// <summary>What quiet playback sets, from what was there: boost off, the lowest state no higher than the setting.</summary>
    public static ProcessorLimits Quiet(ProcessorLimits now, int lowestPercent) =>
        now with { BoostMode = 0, MinPercent = Math.Min(now.MinPercent, Math.Clamp(lowestPercent, 0, 100)) };

    /// <summary>Is quiet playback in force (its marker written)?</summary>
    public bool Active { get { lock (_gate) return _files.FileExists(_markerPath); } }

    /// <summary>A film starts: the processor quietened, unless the setting is off or it already is.</summary>
    public void Begin(string what)
    {
        lock (_gate)
        {
            var s = _settings();
            if (!s.QuietPlayback)
            {
                _log.Line($"quiet playback: {what}: QuietPlayback is off; the processor keeps its limits");
                return;
            }
            if (_files.FileExists(_markerPath))
            {
                _log.Line($"quiet playback: {what}: already quiet; nothing changed");
                return;
            }
            if (_power.Read() is not { } before)
            {
                _log.Warn($"quiet playback: {what}: the power plan's processor limits could not be read; nothing changed");
                return;
            }
            var quiet = Quiet(before, s.QuietPlaybackLowestProcessorPercent);
            if (quiet == before)
            {
                _log.Line($"quiet playback: {what}: already as quiet as asked ({before}); nothing changed");
                return;
            }
            try
            {
                _files.CreateDirectory(Path.GetDirectoryName(_markerPath)!);
                _files.WriteAllText(_markerPath, JsonSerializer.Serialize(before));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Without the marker a crash could not put the plan back: change nothing.
                _log.Warn($"quiet playback: {what}: could not save the plan's values ({ex.Message}); nothing changed");
                return;
            }
            _log.Line($"quiet playback: {what}: before {before}; setting {quiet}");
            bool ok = _power.Apply(quiet);
            var after = _power.Read();
            if (!ok)
            {
                _log.Warn($"quiet playback: {what}: Windows refused the change; now {after?.ToString() ?? "unreadable"}; putting the plan back");
                RestoreLocked("the change was refused");
                return;
            }
            _log.Line($"quiet playback: {what}: after {after?.ToString() ?? "unreadable"}");
        }
    }

    /// <summary>The film stopped (or the shell closes): the plan's own values back, if quiet playback changed them.</summary>
    public void End(string why)
    {
        lock (_gate) RestoreLocked(why);
    }

    /// <summary>On start: a marker left by a crash puts the plan back.</summary>
    public void Recover()
    {
        lock (_gate)
        {
            if (!_files.FileExists(_markerPath)) return;
            _log.Line("quiet playback: a marker from before (the player did not close cleanly); putting the plan back");
            RestoreLocked("recovery on start");
        }
    }

    private void RestoreLocked(string why)
    {
        if (!_files.FileExists(_markerPath)) return;
        ProcessorLimits? saved;
        try { saved = JsonSerializer.Deserialize<ProcessorLimits>(_files.ReadAllText(_markerPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another program has it just now (a backup, a virus scan): the plan's values are still in it.
            _log.Warn($"quiet playback: {why}: the saved values are in use by another program ({ex.Message}); the marker stays for the next try");
            return;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { saved = null; }
        if (saved is not { Scheme.Length: > 0 })
        {
            _log.Warn($"quiet playback: {why}: the saved values could not be read; marker removed, the plan left as it is");
            TryDelete();
            return;
        }
        var before = _power.Read();
        _log.Line($"quiet playback: {why}: before {before?.ToString() ?? "unreadable"}; putting back {saved}");
        if (!_power.Apply(saved))
        {
            // Kept, so the next stop or start tries again.
            _log.Warn($"quiet playback: {why}: Windows refused the restore; the marker stays for the next try");
            return;
        }
        TryDelete();
        _log.Line($"quiet playback: {why}: after {_power.Read()?.ToString() ?? "unreadable"}");
    }

    private void TryDelete()
    {
        try { _files.Delete(_markerPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warn($"quiet playback: the marker could not be removed ({ex.Message})"); }
    }
}

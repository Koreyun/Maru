using System.Globalization;
using System.Text.Json;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Core.Displays;

/// <summary>What a film's refresh-rate match did: whether the TV changed, to what, and the log line.</summary>
public sealed record RefreshSwitch(bool Changed, DisplayMode? Mode, string Line)
{
    public static readonly RefreshSwitch None = new(false, null, "");

    /// <summary>The player's quiet note while the TV changes rate: "Matching the TV to 23.976 Hz".</summary>
    public string? Note => Changed && Mode is { } m ? $"Matching the TV to {m.Rate.Label} Hz" : null;
}

/// <summary>
/// refresh-rate.json (SessionFiles.RefreshRate): the TV's own mode while a film has switched its
/// rate. Written before the switch and removed once the rate is back, so a crash in between is
/// put right by the next restore (the player, leaving couch mode, or the recovery on start).
/// </summary>
public sealed record RefreshRateMarker(string Monitor, int Width, int Height, int Numerator, int Denominator,
    int AppliedNumerator, int AppliedDenominator, long SinceUtcTicks)
{
    public DisplayMode Previous => new(Width, Height, new RefreshRate(Numerator, Denominator));

    public RefreshRate Applied => new(AppliedNumerator, AppliedDenominator);

    public static RefreshRateMarker For(string monitor, DisplayMode previous, RefreshRate applied, DateTime utcNow) =>
        new(monitor, previous.Width, previous.Height, previous.Rate.Numerator, previous.Rate.Denominator,
            applied.Numerator, applied.Denominator, utcNow.Ticks);

    /// <summary>The marker, or null when there is none or it cannot be read.</summary>
    public static RefreshRateMarker? Read(IFileSystem files, string path) => Read(files, path, out _);

    /// <summary><paramref name="held"/>: there, but another program (a backup, a virus scan) has it just now; not damaged.</summary>
    public static RefreshRateMarker? Read(IFileSystem files, string path, out bool held)
    {
        held = false;
        try
        {
            if (!files.FileExists(path)) return null;
            var m = JsonSerializer.Deserialize<RefreshRateMarker>(files.ReadAllText(path));
            return m is { Monitor.Length: > 0, Width: > 0, Height: > 0, Numerator: > 0, Denominator: > 0 } ? m : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            held = ex is IOException or UnauthorizedAccessException;
            return null;
        }
    }

    public void Write(IFileSystem files, string path)
    {
        files.CreateDirectory(Path.GetDirectoryName(path)!);
        files.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>
/// Matches the TV's refresh rate to a film and puts it back (package P8, Kodi's "Adjust display
/// refresh rate"). Only the TV (TvMonitorId), never a desk screen; only in couch mode; only with
/// MatchRefreshRate on; never a change of size. The TV's own mode is saved in refresh-rate.json
/// before the switch, so every way out puts it back: the player closing, leaving couch mode, and
/// the recovery after a crash. Every change logs the state before, the action and the state
/// after. One switch at a time: the player's thread and a restore never interleave.
/// </summary>
public sealed class RefreshRateSwitcher
{
    private readonly Func<CouchSettings> _settings;
    private readonly Func<IDisplayModes> _modes;
    private readonly Func<bool> _inCouch;
    private readonly IFileSystem _files;
    private readonly Func<string> _markerPath;
    private readonly ILogger _log;
    private readonly Func<DateTime> _utcNow;
    private readonly object _gate = new();

    /// <param name="modes">The screen modes port, asked on every call (the shell's is a dry run until the agent says it runs --live).</param>
    /// <param name="inCouch">Is couch mode on? A film at the desk never changes a screen.</param>
    /// <param name="markerPath">Where refresh-rate.json goes: the session's folder (its dry-run folder in a dry run).</param>
    public RefreshRateSwitcher(Func<CouchSettings> settings, Func<IDisplayModes> modes, Func<bool> inCouch, IFileSystem files,
        Func<string> markerPath, ILogger log, Func<DateTime>? utcNow = null)
    {
        _settings = settings;
        _modes = modes;
        _inCouch = inCouch;
        _files = files;
        _markerPath = markerPath;
        _log = log;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>The rule's options from the settings; whitelist entries that are not rates are skipped (logged).</summary>
    public RefreshMatchOptions Options(CouchSettings s)
    {
        var list = new List<RefreshRate>();
        foreach (var text in s.RefreshMatchWhitelist)
        {
            if (RefreshRate.Parse(text) is { } r) list.Add(r);
            else _log.Warn($"refresh rate: '{text}' in RefreshMatchWhitelist is not a rate; skipped");
        }
        return new(s.RefreshMatchAllowMultiples, list);
    }

    /// <summary>
    /// Could a film be matched now (the setting, couch mode, a TV that is not a desk screen)? No
    /// Windows call: the player asks this before it opens a file, to open it paused.
    /// </summary>
    public bool Wanted(out string why)
    {
        var s = _settings();
        if (!s.MatchRefreshRate) { why = "MatchRefreshRate is off"; return false; }
        if (!_inCouch()) { why = "not in couch mode (the desk screens are never changed)"; return false; }
        if (s.TvMonitorId.Length == 0) { why = "no TV screen is set (TvMonitorId)"; return false; }
        if (IsDesk(s, s.TvMonitorId)) { why = $"the TV screen {s.TvMonitorId} is also listed as a desk screen (DeskMonitorIds); a desk screen is never changed"; return false; }
        why = $"MatchRefreshRate is on, couch mode, TV {s.TvMonitorId}";
        return true;
    }

    /// <summary>
    /// A film with this frame rate is about to play: switch the TV to the rate that fits it
    /// (RefreshRateMatch), logged before, action and after. Changed is false when nothing was
    /// changed (the setting off, not in couch mode, the TV not in use, already right, nothing fits,
    /// or the driver said no). The TV's own mode is kept across films: a next episode at another
    /// rate switches again, and the stop still puts back the mode from before the first film.
    /// </summary>
    public RefreshSwitch Match(double? fps, string what)
    {
        lock (_gate)
        {
            if (!Wanted(out string why))
            {
                _log.Line($"refresh rate: {what}: {why}; the TV keeps its rate");
                return RefreshSwitch.None;
            }
            var s = _settings();
            string tv = s.TvMonitorId;
            var modes = _modes();
            if (modes.Current(tv) is not { } current)
            {
                _log.Line($"refresh rate: {what}: the TV ({tv}) is not a screen in use; nothing changed");
                return RefreshSwitch.None;
            }
            var list = modes.List(tv);
            var choice = RefreshRateMatch.Choose(fps, current, list, Options(s));
            var sameSize = list.Where(m => m.SameSize(current)).Select(m => m.Rate.Label).Distinct();
            string line = $"refresh rate: {what}: {(fps is { } f ? f.ToString("0.###", CultureInfo.InvariantCulture) : "unknown")} fps; TV {tv} at {current}; " +
                          $"rates at {current.Width}x{current.Height}: {string.Join(", ", sameSize)}; {choice.Kind}: {choice.Reason}";
            _log.Line(line);
            string path = _markerPath();
            if (choice.Mode is null && _files.FileExists(path))
            {
                // An earlier film switched the TV and nothing fits this one: the TV's own rate, not the last film's.
                Restore($"{what} fits no rate");
                return new(false, null, line);
            }
            if (!choice.Change || choice.Mode is not { } mode) return new(false, choice.Mode, line);

            var earlier = RefreshRateMarker.Read(_files, path, out bool held);
            if (held)
            {
                // It holds the TV's own rate; written over, the last film's rate would pass for it.
                _log.Warn($"refresh rate: {Path.GetFileName(path)} is in use by another program; the TV keeps {current.Rate}");
                return new(false, null, line);
            }
            // The TV's own mode is the one from before the first film; a marker for another screen or size is stale.
            var previous = earlier is { } e && string.Equals(e.Monitor, tv, StringComparison.OrdinalIgnoreCase) && e.Previous.SameSize(current) ? e.Previous : current;

            int test = modes.Test(tv, mode);
            if (test != 0)
            {
                _log.Warn($"refresh rate: the graphics driver would not accept {mode} on the TV (test code {test}); the TV keeps {current.Rate}");
                return new(false, null, line);
            }

            try { RefreshRateMarker.For(tv, previous, mode.Rate, _utcNow()).Write(_files, path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Without the marker a crash could leave the TV at the film's rate: do not switch.
                _log.Warn($"refresh rate: {Path.GetFileName(path)} could not be written ({ex.Message}); the TV keeps {current.Rate}");
                return new(false, null, line);
            }

            _log.Line($"refresh rate: before: TV {tv} at {current} (its own mode: {previous}); switching to {mode} for {what}");
            int code = modes.Apply(tv, mode);
            var after = modes.Current(tv);
            _log.Line($"refresh rate: after: TV {tv} at {Show(after)} (code {code}, 0 = ok)" +
                      (code == 0 ? $"; {previous.Rate} comes back when the film stops" : ""));
            if (code != 0)
            {
                _log.Warn($"refresh rate: the switch to {mode} failed (code {code}); the film plays at the TV's rate");
                if (earlier is null) Delete(path);
                return new(false, null, line);
            }
            return new(true, mode, line);
        }
    }

    /// <summary>
    /// On entering couch mode, with CouchTvRateForFilms: puts the TV at a rate most films fit
    /// (RefreshRateMatch.FilmFriendly, 119.88 Hz on a 120 Hz TV), so a 23.976, 29.97 or 59.94 film
    /// plays with no switch, and the TV never blanks as a film starts or ends. Not saved as the
    /// TV's setting: the desk layout on leaving is as before. Logged before, action and after.
    /// </summary>
    public bool UseFilmFriendlyRate()
    {
        lock (_gate)
        {
            var s = _settings();
            if (!s.CouchTvRateForFilms || !s.MatchRefreshRate) return false;
            if (!Wanted(out string why))
            {
                _log.Line($"refresh rate: couch mode: {why}; the TV keeps its rate");
                return false;
            }
            string tv = s.TvMonitorId;
            var modes = _modes();
            if (modes.Current(tv) is not { } current)
            {
                _log.Line($"refresh rate: couch mode: the TV ({tv}) is not a screen in use; nothing changed");
                return false;
            }
            if (RefreshRateMatch.FilmFriendly(current, modes.List(tv)) is not { } mode)
            {
                _log.Line($"refresh rate: couch mode: TV {tv} at {current}; {(current.Rate.Hz > 100 ? "already a rate films fit, or none at this size" : "no 119.88 Hz mode at this size")}; left as it is (CouchTvRateForFilms)");
                return false;
            }
            int test = modes.Test(tv, mode);
            if (test != 0)
            {
                _log.Warn($"refresh rate: couch mode: the graphics driver would not accept {mode} on the TV (test code {test}); the TV keeps {current.Rate}");
                return false;
            }
            _log.Line($"refresh rate: couch mode: before: TV {tv} at {current}; switching to {mode}, which 23.976, 29.97 and 59.94 films fit with no switch (CouchTvRateForFilms)");
            _beforeCouch ??= (tv, current);
            int code = modes.Apply(tv, mode);
            _log.Line($"refresh rate: couch mode: after: TV {tv} at {Show(modes.Current(tv))} (code {code}, 0 = ok)");
            return code == 0;
        }
    }

    private (string Tv, DisplayMode Mode)? _beforeCouch;

    /// <summary>
    /// After the desk's screens are back: a TV that stays a screen (CouchDisplay none, or one that is
    /// part of the desk) goes back from the rate <see cref="UseFilmFriendlyRate"/> gave it to its own.
    /// A TV that is off again needs nothing.
    /// </summary>
    public void LeaveFilmFriendlyRate()
    {
        lock (_gate)
        {
            if (_beforeCouch is not { } before) return;
            _beforeCouch = null;
            var modes = _modes();
            if (modes.Current(before.Tv) is not { } now) return;
            if (now.Width != before.Mode.Width || now.Height != before.Mode.Height || RefreshRateMatch.FilmFriendly(before.Mode, [now]) is null)
            {
                _log.Line($"refresh rate: leaving couch mode: TV {before.Tv} at {now}; already changed, left as it is");
                return;
            }
            int code = modes.Restore(before.Tv, before.Mode);
            _log.Line($"refresh rate: leaving couch mode: before: TV {before.Tv} at {now}; putting back {before.Mode}; after: {Show(modes.Current(before.Tv))} (code {code}, 0 = ok)");
        }
    }

    /// <summary>
    /// Puts the TV's own mode back, if a film changed it (refresh-rate.json). Safe to call on
    /// every way out, any number of times: with no marker it does nothing. Not tied to the
    /// setting or couch mode (a switch made earlier is always undone), but it never touches a
    /// desk screen. True when the TV shows its own mode now (or is not in use).
    /// </summary>
    public bool Restore(string why)
    {
        lock (_gate)
        {
            string path = _markerPath();
            if (RefreshRateMarker.Read(_files, path, out bool held) is not { } marker)
            {
                if (held)
                {
                    _log.Warn($"refresh rate: {Path.GetFileName(path)} is in use by another program ({why}); kept, so the next way out tries again");
                    return false;
                }
                if (_files.FileExists(path))
                {
                    _log.Warn($"refresh rate: {Path.GetFileName(path)} cannot be read ({why}); removed, nothing put back");
                    Delete(path);
                }
                return false;
            }
            var s = _settings();
            string tv = marker.Monitor;
            var previous = marker.Previous;
            if (IsDesk(s, tv))
            {
                _log.Warn($"refresh rate: {Path.GetFileName(path)} names {tv}, a desk screen (DeskMonitorIds); a desk screen is never changed. Removed ({why})");
                Delete(path);
                return false;
            }
            var modes = _modes();
            var current = modes.Current(tv);
            if (current is null)
            {
                _log.Line($"refresh rate: {why}: the TV ({tv}) is not a screen in use now; Windows shows its saved {previous.Rate} when it is used again (the switch was never saved)");
                Delete(path);
                return true;
            }
            if (!current.SameSize(previous))
            {
                _log.Warn($"refresh rate: {why}: the TV is at {current}, another size than its own {previous}; left alone");
                Delete(path);
                return false;
            }
            if (current.Rate.SameAs(previous.Rate))
            {
                _log.Line($"refresh rate: {why}: the TV is already at its own {current}; nothing to put back");
                Delete(path);
                return true;
            }
            _log.Line($"refresh rate: before: TV {tv} at {current}; putting back its own {previous} ({why})");
            int code = modes.Restore(tv, previous);
            var after = modes.Current(tv);
            _log.Line($"refresh rate: after: TV {tv} at {Show(after)} (code {code}, 0 = ok)");
            if (code != 0)
            {
                _log.Warn($"refresh rate: putting back {previous} failed (code {code}); {Path.GetFileName(path)} is kept so the next way out tries again");
                return false;
            }
            Delete(path);
            return true;
        }
    }

    /// <summary>The recovery plan's line for a marker left behind, or null (RecoveryRule.Plan).</summary>
    public static string? PlanLine(IFileSystem files, string path) =>
        RefreshRateMarker.Read(files, path) is { } m
            ? $"the TV's refresh rate: {m.Previous.Rate} at {m.Width}x{m.Height} on {m.Monitor} (from {Path.GetFileName(path)}; a film had switched it to {m.Applied})"
            : null;

    private static bool IsDesk(CouchSettings s, string monitorId) =>
        s.DeskMonitorIds.Any(d => string.Equals(d, monitorId, StringComparison.OrdinalIgnoreCase));

    private void Delete(string path)
    {
        try { if (_files.FileExists(path)) _files.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warn($"refresh rate: {Path.GetFileName(path)} could not be removed: {ex.Message}"); }
    }

    private static string Show(DisplayMode? mode) => mode?.ToString() ?? "(not in use)";
}

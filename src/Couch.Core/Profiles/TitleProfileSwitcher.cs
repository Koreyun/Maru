using System.Text.Json;
using Couch.Core.Displays;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Core.Profiles;

/// <summary>
/// title-profile.json (SessionFiles.TitleProfile): how the TV and the sound were before a title's
/// own profile changed them, written before the first change and removed once all is back, so a
/// crash in between is put right by the next way out (the title ending, leaving couch mode, a
/// rollback, the recovery on start, or the shell starting again). The same pattern as
/// refresh-rate.json (RefreshRateMarker).
/// </summary>
public sealed record TitleProfileMarker
{
    public string Monitor { get; init; } = "";

    /// <summary>The title's key ("game:steam:440", "film:12") and its name, for the log and the recovery plan.</summary>
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";

    /// <summary>The TV's own mode before the profile (when <see cref="ModeChanged"/>).</summary>
    public int Width { get; init; }
    public int Height { get; init; }
    public int Numerator { get; init; }
    public int Denominator { get; init; }
    public bool ModeChanged { get; init; }

    /// <summary>The TV's HDR before the profile (when <see cref="HdrChanged"/>).</summary>
    public bool HdrWasOn { get; init; }
    public bool HdrChanged { get; init; }

    /// <summary>Windows' default sound device before the profile (when <see cref="AudioChanged"/>).</summary>
    public string AudioId { get; init; } = "";
    public bool AudioChanged { get; init; }

    public long SinceUtcTicks { get; init; }

    public DisplayMode Previous => new(Width, Height, new RefreshRate(Numerator, Denominator));

    /// <summary>Something was (or is about to be) changed.</summary>
    public bool Any => ModeChanged || HdrChanged || AudioChanged;

    public static TitleProfileMarker? Read(IFileSystem files, string path) => Read(files, path, out _);

    /// <summary><paramref name="held"/>: there, but another program (a backup, a virus scan) has it just now; not damaged.</summary>
    public static TitleProfileMarker? Read(IFileSystem files, string path, out bool held)
    {
        held = false;
        try
        {
            if (!files.FileExists(path)) return null;
            var m = JsonSerializer.Deserialize<TitleProfileMarker>(files.ReadAllText(path));
            return m is { Monitor.Length: > 0 } && (!m.ModeChanged || m is { Width: > 0, Height: > 0, Numerator: > 0, Denominator: > 0 }) ? m : null;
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

    /// <summary>What putting it back means, in a line: "3840x2160 @ 60 Hz, HDR on and the sound device {id}".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (ModeChanged) parts.Add(Previous.ToString());
        if (HdrChanged) parts.Add(HdrWasOn ? "HDR on" : "HDR off");
        if (AudioChanged) parts.Add($"the sound device {(AudioId.Length == 0 ? "-" : AudioId)}");
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }
}

/// <summary>What applying a title's profile did.</summary>
public sealed record TitleProfileResult(bool Changed, bool ModeChanged, string Line)
{
    public static readonly TitleProfileResult None = new(false, false, "");

    /// <summary>The quiet note while the TV changes: "Setting the TV for Alien".</summary>
    public string? Note(string title) => ModeChanged ? $"Setting the TV for {title}" : null;
}

/// <summary>
/// Applies a game's or a film's own picture and sound and
/// puts everything back. Only the TV (TvMonitorId), never a desk screen; only in couch mode; only
/// with ApplyTitleProfiles on. The way things were is saved in title-profile.json before the first
/// change, so every way out puts it back: the title ending, leaving couch mode, a rollback and the
/// recovery after a crash. Changes go mode, HDR, sound; putting back goes sound, HDR, mode. Every
/// change logs the state before, the action and the state after. One change at a time.
/// </summary>
public sealed class TitleProfileSwitcher
{
    private readonly Func<CouchSettings> _settings;
    private readonly Func<ITvPicture> _picture;
    private readonly Func<IAudio> _audio;
    private readonly Func<bool> _inCouch;
    private readonly IFileSystem _files;
    private readonly Func<string> _markerPath;
    private readonly ILogger _log;
    private readonly Func<DateTime> _utcNow;
    private readonly object _gate = new();

    /// <param name="picture">The TV's picture port, asked on every call (a dry run until the agent says it runs --live).</param>
    /// <param name="audio">Windows' sound devices, asked on every call (a dry run likewise).</param>
    /// <param name="inCouch">Is couch mode on? A title at the desk never changes a screen.</param>
    /// <param name="markerPath">Where title-profile.json goes: the session's folder (its dry-run folder in a dry run).</param>
    public TitleProfileSwitcher(Func<CouchSettings> settings, Func<ITvPicture> picture, Func<IAudio> audio, Func<bool> inCouch,
        IFileSystem files, Func<string> markerPath, ILogger log, Func<DateTime>? utcNow = null)
    {
        _settings = settings;
        _picture = picture;
        _audio = audio;
        _inCouch = inCouch;
        _files = files;
        _markerPath = markerPath;
        _log = log;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Could a profile be applied now (the setting, couch mode, a TV that is not a desk screen)? No Windows call.</summary>
    public bool Wanted(out string why)
    {
        var s = _settings();
        if (!s.ApplyTitleProfiles) { why = "ApplyTitleProfiles is off"; return false; }
        if (!_inCouch()) { why = "not in couch mode (the desk screens are never changed)"; return false; }
        if (s.TvMonitorId.Length == 0) { why = "no TV screen is set (TvMonitorId)"; return false; }
        if (IsDesk(s, s.TvMonitorId)) { why = $"the TV screen {s.TvMonitorId} is also listed as a desk screen (DeskMonitorIds); a desk screen is never changed"; return false; }
        why = $"ApplyTitleProfiles is on, couch mode, TV {s.TvMonitorId}";
        return true;
    }

    /// <summary>
    /// The title is about to start: apply its profile (null or empty: none). A profile left by
    /// another title is put back first; the same title again (the next episode) keeps the state
    /// from before the first one. Changed is false when nothing changed.
    /// </summary>
    public TitleProfileResult Apply(string key, string title, TitleProfile? profile)
    {
        lock (_gate)
        {
            string path = _markerPath();
            var earlier = TitleProfileMarker.Read(_files, path, out bool held);
            if (held)
            {
                // What it holds is how the TV was before the last title: written over, that was lost.
                _log.Warn($"title profile: {title}: {Path.GetFileName(path)} is in use by another program; nothing changed");
                return TitleProfileResult.None;
            }
            if (earlier is not null && !string.Equals(earlier.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                RestoreLocked($"{title} starts after {(earlier.Title.Length > 0 ? earlier.Title : earlier.Key)}");
                earlier = TitleProfileMarker.Read(_files, path);
            }
            if (profile is null || profile.IsEmpty)
            {
                if (earlier is not null) RestoreLocked($"{title} has no profile of its own");
                return TitleProfileResult.None;
            }
            if (!Wanted(out string why))
            {
                _log.Line($"title profile: {title}: {profile.Describe()}; {why}; nothing changed");
                return TitleProfileResult.None;
            }
            var s = _settings();
            string tv = s.TvMonitorId;
            var picture = _picture();
            if (picture.Mode(tv) is not { } current)
            {
                _log.Line($"title profile: {title}: the TV ({tv}) is not a screen in use; nothing changed");
                return TitleProfileResult.None;
            }
            var audio = _audio();

            // What to change: decided before anything is touched, so the marker holds all of it.
            DisplayMode? mode = null;
            string modeWhy = "the profile sets no size or rate";
            if (profile.SetsMode)
            {
                (var target, modeWhy) = TitleProfileRules.Target(profile, current, picture.Modes(tv));
                if (target is not null && !(target.SameSize(current) && target.Rate.SameAs(current.Rate)))
                {
                    int test = picture.TestMode(tv, target);
                    if (test == 0) mode = target;
                    else modeWhy = $"the graphics driver would not accept {target} on the TV (test code {test}); it stays at {current}";
                }
            }
            var hdr = picture.Hdr(tv);
            bool? hdrTo = null;
            string hdrWhy = "the profile leaves HDR as it is";
            if (profile.Hdr is { } wantHdr)
            {
                if (hdr is null) hdrWhy = "the TV's HDR cannot be read; left as it is";
                else if (!hdr.Supported) hdrWhy = "the TV has no HDR here; left as it is";
                else if (hdr.On == wantHdr) hdrWhy = $"HDR is already {(wantHdr ? "on" : "off")}";
                else { hdrTo = wantHdr; hdrWhy = $"HDR {(hdr.On ? "on" : "off")} -> {(wantHdr ? "on" : "off")}"; }
            }
            string? audioBefore = null;
            AudioDevice? audioTo = null;
            string audioWhy = "the profile leaves the sound as it is";
            if (profile.AudioDeviceId is { Length: > 0 } wantId)
            {
                try
                {
                    audioBefore = audio.DefaultPlaybackId() ?? "";
                    var devices = audio.PlaybackDevices();
                    var device = devices.FirstOrDefault(d => string.Equals(d.Id, wantId, StringComparison.OrdinalIgnoreCase))
                        ?? (profile.AudioDeviceName is { Length: > 0 } name ? devices.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) : null);
                    if (device is null) audioWhy = $"the sound device {profile.AudioDeviceName ?? wantId} is not connected; the sound stays where it is";
                    else if (string.Equals(device.Id, audioBefore, StringComparison.OrdinalIgnoreCase)) audioWhy = $"the sound already plays on {device.Name}";
                    else { audioTo = device; audioWhy = $"the sound {Dash(audioBefore)} -> {device.Name}"; }
                }
                catch (Exception ex) { audioWhy = $"the sound devices could not be read ({ex.Message}); left as they are"; }
            }

            string line = $"title profile: {title} ({key}): {profile.Describe()}; TV {tv} at {current}, {Show(hdr)}; mode: {modeWhy}; HDR: {hdrWhy}; sound: {audioWhy}";
            _log.Line(line);
            if (mode is null && hdrTo is null && audioTo is null) return new(false, false, line);

            var marker = new TitleProfileMarker
            {
                Monitor = tv, Key = key, Title = title,
                Width = earlier?.ModeChanged == true ? earlier.Width : current.Width,
                Height = earlier?.ModeChanged == true ? earlier.Height : current.Height,
                Numerator = earlier?.ModeChanged == true ? earlier.Numerator : current.Rate.Numerator,
                Denominator = earlier?.ModeChanged == true ? earlier.Denominator : current.Rate.Denominator,
                ModeChanged = earlier?.ModeChanged == true || mode is not null,
                HdrWasOn = earlier?.HdrChanged == true ? earlier.HdrWasOn : hdr?.On == true,
                HdrChanged = earlier?.HdrChanged == true || hdrTo is not null,
                AudioId = earlier?.AudioChanged == true ? earlier.AudioId : audioBefore ?? "",
                AudioChanged = earlier?.AudioChanged == true || audioTo is not null,
                SinceUtcTicks = earlier?.SinceUtcTicks ?? _utcNow().Ticks,
            };
            try { marker.Write(_files, path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Without the marker a crash could leave the TV as the title had it: change nothing.
                _log.Warn($"title profile: {Path.GetFileName(path)} could not be written ({ex.Message}); nothing changed");
                return new(false, false, line);
            }

            bool changed = false, modeChanged = false;
            if (mode is not null)
            {
                _log.Line($"title profile: before: TV {tv} at {current}; switching to {mode} for {title}");
                int code = picture.SetMode(tv, mode);
                _log.Line($"title profile: after: TV {tv} at {Show(picture.Mode(tv))} (code {code}, 0 = ok)");
                if (code == 0) changed = modeChanged = true;
                else _log.Warn($"title profile: the switch to {mode} failed (code {code}); the TV stays at {current}");
            }
            if (hdrTo is { } on)
            {
                _log.Line($"title profile: before: TV {tv} {Show(hdr)}; switching HDR {(on ? "on" : "off")} for {title}");
                int code = picture.SetHdr(tv, on);
                _log.Line($"title profile: after: TV {tv} {Show(picture.Hdr(tv))} (code {code}, 0 = ok)");
                if (code == 0) changed = true;
                else _log.Warn($"title profile: switching HDR {(on ? "on" : "off")} failed (code {code})");
            }
            if (audioTo is { } device2)
            {
                _log.Line($"title profile: before: sound on {Dash(audioBefore ?? "")}; switching to {device2.Name} ({device2.Id}) for {title}");
                try
                {
                    audio.SetDefault(device2.Id);
                    changed = true;
                }
                catch (Exception ex) { _log.Warn($"title profile: the sound could not be moved to {device2.Name}: {ex.Message}"); }
                _log.Line($"title profile: after: sound on {Dash(SafeDefault(audio))}");
            }
            if (changed) _log.Line($"title profile: {marker.Describe()} comes back when {title} ends");
            else if (earlier is null) Delete(path);
            return new(changed, modeChanged, line);
        }
    }

    /// <summary>
    /// Puts back what a title's profile changed (title-profile.json). Safe on every way out, any
    /// number of times: with no marker it does nothing. Not tied to the setting or couch mode (a
    /// change made earlier is always undone), but it never touches a desk screen. True when all
    /// is back (or there was nothing to put back).
    /// </summary>
    public bool Restore(string why)
    {
        lock (_gate) return RestoreLocked(why);
    }

    private bool RestoreLocked(string why)
    {
        string path = _markerPath();
        if (TitleProfileMarker.Read(_files, path, out bool held) is not { } m)
        {
            if (held)
            {
                _log.Warn($"title profile: {Path.GetFileName(path)} is in use by another program ({why}); kept, so the next way out tries again");
                return false;
            }
            if (_files.FileExists(path))
            {
                _log.Warn($"title profile: {Path.GetFileName(path)} cannot be read ({why}); removed, nothing put back");
                Delete(path);
            }
            return true;
        }
        var s = _settings();
        string tv = m.Monitor;
        if (IsDesk(s, tv))
        {
            _log.Warn($"title profile: {Path.GetFileName(path)} names {tv}, a desk screen (DeskMonitorIds); a desk screen is never changed. Removed ({why})");
            Delete(path);
            return false;
        }
        _log.Line($"title profile: putting back {m.Describe()} after {(m.Title.Length > 0 ? m.Title : m.Key)} ({why})");
        bool ok = true;
        var left = m; // what is still to put back, for the next way out
        var picture = _picture();
        // Sound first, then HDR, then the mode: the reverse of applying.
        if (m.AudioChanged && m.AudioId.Length > 0)
        {
            var audio = _audio();
            string now = SafeDefault(audio);
            if (string.Equals(now, m.AudioId, StringComparison.OrdinalIgnoreCase))
            {
                _log.Line($"title profile: the sound is already on {m.AudioId}; nothing to put back");
                left = left with { AudioChanged = false };
            }
            else
            {
                _log.Line($"title profile: before: sound on {Dash(now)}; putting back {m.AudioId}");
                try { audio.SetDefault(m.AudioId); left = left with { AudioChanged = false }; }
                catch (Exception ex) { ok = false; _log.Warn($"title profile: the sound could not be put back: {ex.Message}"); }
                _log.Line($"title profile: after: sound on {Dash(SafeDefault(audio))}");
            }
        }
        var current = picture.Mode(tv);
        if (current is null && (m.ModeChanged || m.HdrChanged))
        {
            // The mode was never saved, so Windows shows the TV's own when it is used again. HDR is a
            // switch Windows keeps for each screen: that waits until the TV is in use.
            _log.Line($"title profile: the TV ({tv}) is not a screen in use now; Windows shows its saved mode when it is used again (the change was never saved)"
                + (m.HdrChanged ? "; HDR is put back on a later way out" : ""));
            left = left with { ModeChanged = false };
            if (m.HdrChanged) ok = false;
        }
        else
        {
            if (m.HdrChanged)
            {
                var hdr = picture.Hdr(tv);
                if (hdr is not null && hdr.On == m.HdrWasOn)
                {
                    _log.Line($"title profile: the TV is already {Show(hdr)}; nothing to put back");
                    left = left with { HdrChanged = false };
                }
                else
                {
                    _log.Line($"title profile: before: TV {tv} {Show(hdr)}; putting HDR back {(m.HdrWasOn ? "on" : "off")}");
                    int code = picture.SetHdr(tv, m.HdrWasOn);
                    _log.Line($"title profile: after: TV {tv} {Show(picture.Hdr(tv))} (code {code}, 0 = ok)");
                    if (code != 0) ok = false;
                    else left = left with { HdrChanged = false };
                }
            }
            if (m.ModeChanged && current is not null)
            {
                var previous = m.Previous;
                if (current.SameSize(previous) && current.Rate.SameAs(previous.Rate)) _log.Line($"title profile: the TV is already at its own {current}; nothing to put back");
                else
                {
                    _log.Line($"title profile: before: TV {tv} at {current}; putting back its own {previous}");
                    int code = picture.SetMode(tv, previous);
                    _log.Line($"title profile: after: TV {tv} at {Show(picture.Mode(tv))} (code {code}, 0 = ok)");
                    if (code != 0) ok = false;
                    else left = left with { ModeChanged = false };
                }
            }
        }
        if (!ok)
        {
            _log.Warn($"title profile: not everything came back; {Path.GetFileName(path)} is kept so the next way out tries again");
            // Only what is still to do: the sound put back twice would move whatever was chosen since.
            if (left != m) Rewrite(left, path);
            return false;
        }
        Delete(path);
        return true;
    }

    /// <summary>
    /// Couch mode ended and the desk's own sound is back: a title's sound that could not be put back
    /// on the way (the TV's device had gone) is settled. Kept, the next title to end at the desk moved
    /// the desk's sound to the TV.
    /// </summary>
    public void SoundSettled()
    {
        lock (_gate)
        {
            string path = _markerPath();
            if (TitleProfileMarker.Read(_files, path) is not { AudioChanged: true } m) return;
            _log.Line("title profile: the desk's own sound is back; the title's is no longer waiting to be put back");
            if (m with { AudioChanged = false } is { Any: true } left) Rewrite(left, path);
            else Delete(path);
        }
    }

    private void Rewrite(TitleProfileMarker marker, string path)
    {
        try { marker.Write(_files, path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warn($"title profile: {Path.GetFileName(path)} could not be written ({ex.Message})"); }
    }

    /// <summary>The recovery plan's line for a marker left behind, or null (RecoveryRule.Plan).</summary>
    public static string? PlanLine(IFileSystem files, string path) =>
        TitleProfileMarker.Read(files, path) is { } m
            ? $"the TV's picture and sound from before {(m.Title.Length > 0 ? m.Title : m.Key)}'s own profile: {m.Describe()} on {m.Monitor} (from {Path.GetFileName(path)})"
            : null;

    private static bool IsDesk(CouchSettings s, string monitorId) =>
        s.DeskMonitorIds.Any(d => string.Equals(d, monitorId, StringComparison.OrdinalIgnoreCase));

    private void Delete(string path)
    {
        try { if (_files.FileExists(path)) _files.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warn($"title profile: {Path.GetFileName(path)} could not be removed: {ex.Message}"); }
    }

    private static string SafeDefault(IAudio audio)
    {
        try { return audio.DefaultPlaybackId() ?? ""; }
        catch { return ""; }
    }

    private static string Show(DisplayMode? mode) => mode?.ToString() ?? "(not in use)";

    private static string Show(HdrState? hdr) => hdr?.ToString() ?? "HDR unknown";

    private static string Dash(string s) => s.Length == 0 ? "-" : s;
}

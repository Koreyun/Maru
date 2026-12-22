using System.Text.Json;
using Couch.Core.Audio.Surround;
using Couch.Core.IO;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Audio;

/// <summary>Windows' own per-app sound device (what its Volume mixer sets), by process. "" is Windows' default device.</summary>
public interface IAppSoundDevices
{
    /// <summary>The app's processes now; empty when it is closed.</summary>
    IReadOnlyList<int> Processes(string app);

    /// <summary>One of them has a running sound stream.</summary>
    bool Playing(string app);

    /// <summary>The device Windows keeps for the process's app; null when it could not be read.</summary>
    string? Get(int process);
    bool Set(int process, string deviceId);

    /// <summary>The process is still the one started at that time.</summary>
    bool Alive(int process, long startTicks);
    (int Process, long StartTicks) Self { get; }
}

/// <summary>What was changed, kept on disk until it is put back.</summary>
/// <param name="App">The app's process name.</param>
/// <param name="Before">The device Windows kept for it before; "" for Windows' default.</param>
/// <param name="Owner">The Maru process that changed it: while it runs, nobody else puts it back.</param>
public sealed record SavedAppSound(string App, string Before, string During, int Owner, long OwnerStartTicks);

/// <summary>
/// Sends one app's sound to a device and back, remembering where it was in a small file first. Windows
/// keeps such a choice for good, so one that is not put back would leave the app silent at the desk:
/// the tray's program puts back what a crashed shell left (<see cref="PutBackLeftover"/>), waiting for
/// the app to run when it is closed (Windows takes the change for a running app only).
/// </summary>
public sealed class AppSoundRoute(string app, IAppSoundDevices devices, IFileSystem files, string path, ILogger log) : IAppSoundRoute
{
    public const string FileName = "app-sound.json";

    /// <summary>Edge's, for the YouTube tile's sound (Shell MusicSpreadHost); Spotify's is <see cref="FileName"/>.</summary>
    public const string EdgeFileName = "app-sound-edge.json";

    /// <summary>Edge's process name: Windows keeps an app's device by its program, so the YouTube tile's Edge is moved with it.</summary>
    public const string EdgeApp = "msedge";

    private SavedAppSound? _refused; // said already that Windows refuses this one

    public bool Playing => devices.Playing(app);

    public bool MoveTo(string deviceId, out string why)
    {
        var running = devices.Processes(app);
        if (running.Count == 0) { why = $"{app} is not running"; return false; }
        // One left by an earlier run knows where the sound was before Maru; what Windows says now is Maru's own change.
        var kept = Load(out bool held);
        if (held) { why = $"where {app} played before could not be read just now"; return false; }
        string? before = kept?.Before ?? Where(running);
        if (before is null) { why = $"Windows would not say where {app} plays"; return false; }
        var (self, start) = devices.Self;
        try { files.WriteAllText(path, JsonSerializer.Serialize(new SavedAppSound(app, before, deviceId, self, start))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            why = $"where {app} plays could not be kept for putting it back ({ex.Message})";
            return false;
        }
        bool ok = SetAll(running, deviceId);
        log.Line($"sound: {app}: before: {Name(before)}; sent to {Name(deviceId)}; after: {Name(Where(running))}");
        if (ok) { why = ""; return true; }
        why = $"Windows refused to move {app}'s sound";
        PutBack();
        return false;
    }

    public bool PutBack()
    {
        if (Load(out bool held) is not { } saved) return !held;
        var running = devices.Processes(saved.App);
        if (running.Count == 0) return false;
        string? now = Where(running);
        // Somebody chose another device in Windows meanwhile: that is theirs to keep.
        if (now is not null && !Same(now, saved.During) && !Same(now, saved.Before))
            log.Line($"sound: {saved.App} was moved to {Name(now)} by someone else; left there");
        else if (!SetAll(running, saved.Before))
        {
            // Once: Edge's helpers left after the YouTube tile refuse for as long as they are all that runs
            // of it, and every try said so, 17,000 lines a day (2026-12-20).
            if (saved != _refused) log.Warn($"sound: {saved.App} could not be put back on {Name(saved.Before)}; tried again until it takes it (said once)");
            _refused = saved;
            return false;
        }
        else log.Line($"sound: {saved.App}: before: {Name(now)}; put back; after: {Name(Where(running))}");
        _refused = null;
        try { files.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Warn($"sound: {path} could not be removed ({ex.Message})"); }
        return true;
    }

    /// <summary>For the tray's program: puts back what a shell that is gone left behind. True when nothing is left.</summary>
    public bool PutBackLeftover() => Load(out bool held) is not { } saved ? !held : !devices.Alive(saved.Owner, saved.OwnerStartTicks) && PutBack();

    /// <summary>
    /// Where the app plays, from the first of its processes Windows answers for: some never do
    /// (Edge's helpers refused, 2026-12-19, so the YouTube tile's sound was never moved).
    /// </summary>
    private string? Where(IReadOnlyList<int> running)
    {
        foreach (int p in running)
            if (devices.Get(p) is { } device) return device;
        return null;
    }

    private bool SetAll(IReadOnlyList<int> running, string deviceId)
    {
        // Windows keeps it by app, not by process: one that took it is enough (helpers may end meanwhile).
        bool any = false;
        foreach (int p in running) any |= devices.Set(p, deviceId);
        return any;
    }

    /// <param name="held">The file is there but another program holds it: what it says is not known
    /// (taking it for "nothing kept" would overwrite where the sound was, or count as put back).</param>
    private SavedAppSound? Load(out bool held)
    {
        held = false;
        try { return files.FileExists(path) ? JsonSerializer.Deserialize<SavedAppSound>(files.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"sound: {path} could not be read just now ({ex.Message}); tried again later");
            held = true;
            return null;
        }
        catch (JsonException ex)
        {
            log.Warn($"sound: {path} could not be read ({ex.Message})");
            return null;
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Name(string? device) => device is null ? "unknown" : device.Length == 0 ? "Windows' default device" : device;
}

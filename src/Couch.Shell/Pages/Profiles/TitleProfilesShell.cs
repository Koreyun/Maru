using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Displays;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Profiles;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Shell.Pages.Media;
using Serilog;

namespace Couch.Shell.Pages.Profiles;

/// <summary>
/// A title's own picture and sound in the shell: the saved
/// profiles (library.db's title_profiles), what the Picture and sound sheet offers (the TV's modes,
/// Windows' sound devices, both only read), and applying and putting back through Core's
/// TitleProfileSwitcher: before a game launches (GamePlayController.BeforeLaunch) or a film plays
/// (the player's refresh-rate hook), back when it ends. Changes go through DryRun.TvPicture and
/// DryRun.Audio unless the agent runs --live; title-profile.json goes where the agent's session
/// keeps its files, so leaving couch mode and the recovery on start find it. One change at a time,
/// never on the interface thread.
/// </summary>
public sealed class TitleProfilesShell
{
    private readonly ITitleProfiles _store;
    private readonly TitleProfileSwitcher _switcher;
    private readonly Func<IReadOnlyList<DisplayMode>> _tvModes;
    private readonly Func<IReadOnlyList<AudioDevice>> _devices;
    private readonly Func<int> _pauseSeconds;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _one = new(1, 1);

    public TitleProfilesShell(ITitleProfiles store, TitleProfileSwitcher switcher, Func<IReadOnlyList<DisplayMode>> tvModes,
        Func<IReadOnlyList<AudioDevice>> devices, Func<int> pauseSeconds, ILogger log, Func<TimeSpan, Task>? delay = null)
    {
        _store = store;
        _switcher = switcher;
        _tvModes = tvModes;
        _devices = devices;
        _pauseSeconds = pauseSeconds;
        _log = log;
        _delay = delay ?? (t => Task.Delay(t));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Host.ShellHost, TitleProfilesShell?[]> Shells = new();

    /// <summary>The shell's one (games and films share it, so one change happens at a time); null off Windows.</summary>
    public static TitleProfilesShell? For(Host.ShellHost host) => Shells.GetValue(host, h =>
    {
        string? db = null;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            db = Couch.Library.Data.SqliteGameLibrary.DefaultPath(Couch.Platform.Windows.WindowsAppPaths.Create());
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return [null];
        return [Real(h, () => global::Couch.Shell.Pages.Settings.SettingsRoutes.For(h).Store.Load(), db, h.Log)];
    })[0];

    /// <summary>
    /// The shell's, wired as MediaRoute wires the refresh-rate match: the TV's real modes and HDR
    /// read for real; a change made only when the agent says it runs --live, only in couch mode;
    /// profiles in library.db beside the games.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    public static TitleProfilesShell? Real(Host.ShellHost host, Func<CouchSettings> settings, string? libraryDb, ILogger log)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return null;
        var paths = Couch.Platform.Windows.WindowsAppPaths.Create();
        ITitleProfiles store;
        try { store = libraryDb is not null ? new Couch.Library.Data.SqliteTitleProfiles(libraryDb, log) : new InMemoryTitleProfiles(); }
        catch (Exception ex)
        {
            log.Warn($"title profile: library.db's title_profiles could not be opened ({ex.Message}); kept in memory this time");
            store = new InMemoryTitleProfiles();
        }
        var picture = new Couch.Platform.Windows.Displays.WindowsTvPicture();
        var dryPicture = new DryRun.TvPicture(picture, log);
        var audio = new Couch.Platform.Windows.Audio.WindowsAudio();
        var dryAudio = new DryRun.Audio(audio, log);
        // Live or dry run as the agent last said: during a short drop of the link AgentLive reads false,
        // and a restore then looked in dry-run\ and left the real marker (and the TV's mode) in place.
        bool lastLive = false;
        bool Live() => host.AgentConnected ? (lastLive = host.AgentLive) : lastLive;
        string Folder() => Live() ? paths.DataDirectory : System.IO.Path.Combine(paths.DataDirectory, "dry-run");
        var switcher = new TitleProfileSwitcher(settings, () => Live() ? picture : dryPicture, () => Live() ? audio : dryAudio,
            () => host.AgentConnected && host.Watchdog.InCouch, new PhysicalFileSystem(), () => new SessionFiles(Folder()).TitleProfile, log);
        IReadOnlyList<DisplayMode> Modes()
        {
            try { return picture.Modes(settings().TvMonitorId); }
            catch (Exception ex) { log.Warn($"title profile: the TV's modes could not be read ({ex.Message})"); return []; }
        }
        IReadOnlyList<AudioDevice> Devices()
        {
            try { return audio.PlaybackDevices(); }
            catch (Exception ex) { log.Warn($"title profile: the sound devices could not be read ({ex.Message})"); return []; }
        }
        return new TitleProfilesShell(store, switcher, Modes, Devices, () => settings().TitleProfilePauseSeconds, log);
    }

    /// <summary>Profiles in memory with made-up modes and devices (screenshots and tests): nothing is ever changed.</summary>
    public static TitleProfilesShell Sample(ITitleProfiles? store = null, IReadOnlyList<DisplayMode>? modes = null, IReadOnlyList<AudioDevice>? devices = null) =>
        new(store ?? new InMemoryTitleProfiles(),
            new TitleProfileSwitcher(() => new CouchSettings(), () => NoTvPicture.Instance, () => new NoAudio(), () => false, new MemoryFileSystem(), () => @"M:\title-profile.json", Serilog.Core.Logger.None),
            () => modes ?? [], () => devices ?? SampleDevices, () => 0, Serilog.Core.Logger.None);

    public static readonly IReadOnlyList<AudioDevice> SampleDevices =
    [
        new("{tv}", "HISENSE (NVIDIA High Definition Audio)"),
        new("{receiver}", "Denon AVR-X1800H (NVIDIA High Definition Audio)"),
        new("{headset}", "Headset (Xbox Wireless Headset)"),
    ];

    public TitleProfileSwitcher Switcher => _switcher;

    public TitleProfile? Get(string key)
    {
        try { return _store.Get(key); }
        catch (Exception ex) { _log.Warn($"title profile: {key} could not be read: {ex.Message}"); return null; }
    }

    public void Set(string key, TitleProfile? profile)
    {
        try { _store.Set(key, profile); }
        catch (Exception ex) { _log.Warn($"title profile: {key} could not be saved: {ex.Message}"); }
    }

    /// <summary>The TV's modes for the sheet, or the usual 4K TV modes when the TV is not a screen now (at the desk).</summary>
    public IReadOnlyList<DisplayMode> TvModes(out bool fromTheTv)
    {
        var modes = _tvModes();
        fromTheTv = modes.Count > 0;
        return fromTheTv ? modes : TitleProfileRules.UsualTvModes;
    }

    public IReadOnlyList<AudioDevice> Devices() => _devices();

    /// <summary>Could a profile be applied now (the setting, couch mode, the TV)? Quick: no Windows call.</summary>
    public bool Wanted() => _switcher.Wanted(out _);

    /// <summary>Applies the title's profile (or puts back one left by another title), off the interface thread, then waits for the TV after a mode change.</summary>
    public async Task<TitleProfileResult> ApplyAsync(string key, string title, Action<string>? note = null)
    {
        var profile = Get(key);
        TitleProfileResult result;
        await _one.WaitAsync().ConfigureAwait(false);
        try { result = await Task.Run(() => _switcher.Apply(key, title, profile)).ConfigureAwait(false); }
        catch (Exception ex)
        {
            _log.Warn($"title profile: applying {title}'s profile failed: {ex.GetType().Name}: {ex.Message}");
            result = TitleProfileResult.None;
        }
        finally { _one.Release(); }
        int wait = Math.Clamp(_pauseSeconds(), 0, 10);
        if (result.ModeChanged)
        {
            if (result.Note(title) is { } text) note?.Invoke(text);
            if (wait > 0)
            {
                _log.Line($"title profile: waiting {wait} s for the TV to find the new signal before {title} starts (TitleProfilePauseSeconds)");
                await _delay(TimeSpan.FromSeconds(wait)).ConfigureAwait(false);
            }
        }
        return result;
    }

    /// <summary>Puts back what a title's profile changed; does nothing otherwise. Safe on every way out.</summary>
    public async Task RestoreAsync(string why)
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try { await Task.Run(() => _switcher.Restore(why)).ConfigureAwait(false); }
        catch (Exception ex) { _log.Warn($"title profile: putting the TV and the sound back failed: {ex.GetType().Name}: {ex.Message}"); }
        finally { _one.Release(); }
    }

    /// <summary>The player's hook: the film's own profile around the refresh-rate match (<paramref name="inner"/>, null when there is none).</summary>
    public IRefreshMatch Around(IRefreshMatch? inner) => new TitleProfileRefreshMatch(this, inner, _log);

    private sealed class NoAudio : IAudio
    {
        public string? DefaultPlaybackId() => null;
        public IReadOnlyList<AudioDevice> PlaybackDevices() => [];
        public void SetDefault(string id) { }
        public string? DefaultCommunicationsId() => null;
        public void SetDefaultCommunications(string id) { }
    }
}

/// <summary>
/// A film's or show's own picture and sound around the player's refresh-rate match (P8): before
/// the file plays, its profile is applied; when the profile sets a size or a rate it decides the
/// TV's mode and the match stands aside (TitleProfileRules.OverridesRefreshMatch); otherwise the
/// match runs after it as before. Every way out puts back the film's rate first, then the profile.
/// </summary>
public sealed class TitleProfileRefreshMatch(TitleProfilesShell titles, IRefreshMatch? inner, ILogger log) : IRefreshMatch
{
    private string? _key;
    private string _title = "";

    public void Opening(PlayRequest request)
    {
        _key = request.IsExtra ? null : (request.ProfileFilmId ?? request.FilmId) is { } f ? TitleKeys.Film(f) : request.ShowId is { } s ? TitleKeys.Show(s) : null;
        _title = request.Title;
        inner?.Opening(request);
    }

    private TitleProfile? Profile => _key is null ? null : titles.Get(_key);

    /// <summary>Hold the file paused when the match wants it, or when this title has a profile to apply now.</summary>
    public bool Wanted() => inner?.Wanted() == true || (Profile is { IsEmpty: false } && titles.Wanted());

    public async Task<RefreshSwitch> SwitchAsync(double? fps, string what, Action<string> note)
    {
        // Before anything is waited for: the player can close during the first step too.
        int generation = Volatile.Read(ref _generation);
        var profile = Profile;
        bool overrides = TitleProfileRules.OverridesRefreshMatch(profile) && titles.Wanted();
        if (overrides && inner is not null)
        {
            // An earlier episode's matched rate goes back first: the profile's mode is set from the TV's own.
            await inner.RestoreAsync($"{what} has its own picture settings").ConfigureAwait(false);
        }
        if (Volatile.Read(ref _generation) != generation)
        {
            log.Line($"refresh rate: {what}: the player closed before its own settings were applied; the TV is left as it was put back");
            return RefreshSwitch.None;
        }
        if (_key is not null) await titles.ApplyAsync(_key, _title, note).ConfigureAwait(false);
        else await titles.RestoreAsync($"{what} is not a film or show of the library").ConfigureAwait(false);
        if (Volatile.Read(ref _generation) != generation)
        {
            // The player closed (B, or the file failed) while the profile was applied: its restore has
            // already run, so the film's rate is not set now, and what Apply finished after it goes back.
            log.Line($"refresh rate: {what}: the player closed while its own settings were applied; the TV is not switched, and they are put back");
            await titles.RestoreAsync("the player closed while its settings were applied").ConfigureAwait(false);
            return RefreshSwitch.None;
        }
        if (overrides)
        {
            log.Line($"refresh rate: {what}: its own picture settings set the TV's mode ({profile!.Describe()}); matching the TV to the film stands aside");
            return RefreshSwitch.None;
        }
        return inner is null ? RefreshSwitch.None : await inner.SwitchAsync(fps, what, note).ConfigureAwait(false);
    }

    private int _generation;

    public async Task RestoreAsync(string why)
    {
        Interlocked.Increment(ref _generation);
        // The film's rate was set on top of the profile's mode: it comes back first.
        if (inner is not null) await inner.RestoreAsync(why).ConfigureAwait(false);
        await titles.RestoreAsync(why).ConfigureAwait(false);
    }
}

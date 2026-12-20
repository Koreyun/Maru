using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Couch.Core.Browse;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Profiles;
using Couch.Core.Secrets;
using Serilog;

namespace Couch.Shell.Pages.Profiles;

/// <summary>
/// The profile in use, for the whole shell: the profiles and
/// PIN from profiles.json, the one in use and its own data, and the scope every screen asks
/// (what a Kids profile may see; favourites, Continue and stats per profile). Changing profile
/// raises <see cref="Changed"/> on the thread that changed it (the interface thread). No Avalonia,
/// so it is tested with files in memory and a stand-in for DPAPI.
/// </summary>
public sealed class ProfilesShell
{
    private static readonly ConditionalWeakTable<Host.ShellHost, ProfilesShell> Shells = new();

    private readonly ProfileStore _store;
    private readonly ProfileDataStore _data;
    private readonly Func<bool> _allowUnrated;
    private readonly Func<DateTime> _utcNow;
    private readonly ILogger _log;
    private ProfileList _list;

    public ProfilesShell(ProfileStore store, ProfileDataStore data, PinLock pin, Func<bool> allowUnrated, Func<DateTime> utcNow, ILogger log)
    {
        _store = store;
        _data = data;
        Pin = pin;
        _allowUnrated = allowUnrated;
        _utcNow = utcNow;
        _log = log;
        _list = store.Load();
        // Held for a moment by another program (a backup, a virus scan): "Everyone" alone is not the
        // list, and starting so would let a Kids profile out without the PIN.
        for (int i = 0; i < 4 && store.LastLoadHeld; i++)
        {
            System.Threading.Thread.Sleep(50);
            _list = store.Load();
        }
        Current = _list.Find(_list.Last);
        Scope = Make(Current);
        _log.Line($"profiles: {_list.Profiles.Count} profile(s); starting as {Current.Name}{(Current.Kids ? " (kids)" : "")}; PIN {(_list.HasPin ? "set" : "not set")}");
    }

    /// <summary>The shell's: profiles.json and profiles\ in Maru's data folder, the PIN sealed with DPAPI.</summary>
    public static ProfilesShell For(Host.ShellHost host) => Shells.GetValue(host, h => Create(h.Log,
        () => global::Couch.Shell.Pages.Settings.SettingsRoutes.For(h).Store.Load().KidsAllowUnrated));

    private static ProfilesShell Create(ILogger log, Func<bool> allowUnrated)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            var paths = Couch.Platform.Windows.WindowsAppPaths.Create();
            var files = new PhysicalFileSystem();
            return new ProfilesShell(new ProfileStore(files, ProfileStore.PathIn(paths), log), new ProfileDataStore(files, ProfileDataStore.FolderIn(paths), log),
                new PinLock(new Couch.Platform.Windows.Secrets.DpapiProtector(), () => DateTime.UtcNow), allowUnrated, () => DateTime.UtcNow, log);
        }
        return InMemory();
    }

    /// <summary>Profiles in memory (screenshots and tests): these people besides Everyone, the PIN "0000" sealed by a stand-in.</summary>
    public static ProfilesShell InMemory(IEnumerable<UserProfile>? people = null, string? current = null, Func<DateTime>? utcNow = null, string? pin = "0000")
    {
        var files = new MemoryFileSystem();
        var now = utcNow ?? (() => DateTime.UtcNow);
        var pinLock = new PinLock(new MemoryProtector(), now);
        var store = new ProfileStore(files, @"M:\profiles.json", Serilog.Core.Logger.None);
        store.Save(new ProfileList
        {
            Profiles = [UserProfile.Everyone, .. people ?? []],
            Pin = pin is null ? "" : pinLock.Seal(pin),
            Last = current ?? UserProfile.EveryoneId,
        });
        return new ProfilesShell(store, new ProfileDataStore(files, @"M:\profiles", Serilog.Core.Logger.None), pinLock, () => false, now, Serilog.Core.Logger.None);
    }

    public PinLock Pin { get; }

    public IReadOnlyList<UserProfile> All => _list.Profiles;

    /// <summary>"Who's watching?" is asked: more than one profile.</summary>
    public bool AskWho => _list.AskWho;

    public UserProfile Current { get; private set; }

    public ProfileScope Scope { get; private set; }

    /// <summary>Raised after the profile in use (or its data, or the list) changed.</summary>
    public event Action? Changed;

    /// <summary>Reads profiles.json again (the desk window may have changed it); keeps the profile in use when it is still there.</summary>
    public void Reload()
    {
        var list = _store.Load();
        // Held by another program just now: "Everyone only" is not the list, and taking it left a
        // Kids profile without the PIN. What was read before stands.
        if (_store.LastLoadHeld) return;
        _list = list;
        var still = _list.Find(Current.Id);
        // Its limits changed at the desk (or it was deleted there): every page builds again for it.
        bool changed = still != Current || (still.Kids && Scope.AllowUnrated != _allowUnrated());
        var had = string.Equals(still.Id, Current.Id, StringComparison.OrdinalIgnoreCase) ? Scope.Data : null;
        Current = still;
        Scope = Make(still);
        // Its own data held just now: what was read before stands, not an empty page.
        if (had is not null && !still.IsEveryone && _data.HeldAtLoad(still.Id)) Scope = new ProfileScope(still, had, _allowUnrated());
        if (changed)
        {
            _log.Line($"profiles: {still.Name} as changed in the desk window{(still.Kids ? $" (kids: {still.Limits})" : "")}");
            Changed?.Invoke();
        }
    }

    /// <summary>Leaving the profile in use for <paramref name="to"/> needs the PIN (the profile in use is a Kids profile).</summary>
    public bool NeedsPin(UserProfile to) => Current.Kids && !string.Equals(to.Id, Current.Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks a PIN typed on the pad (rate-limited by PinLock).</summary>
    public PinAnswer TryPin(string pin)
    {
        var answer = Pin.Try(pin, _list.Pin);
        _log.Line($"profiles: PIN tried: {answer.Outcome}{(answer.LockedUntilUtc is { } u ? $" (locked until {u:HH:mm:ss} UTC)" : "")}");
        return answer;
    }

    /// <summary>Makes <paramref name="profile"/> the one in use. The PIN, when needed, was checked by the caller.</summary>
    public void Choose(UserProfile profile, string why)
    {
        // The desk window may have saved since the list was read (a PIN, a limit, a new profile):
        // the whole list is written below, so it is read again first, or that was lost.
        var fresh = _store.Load();
        bool there = fresh.Profiles.Any(x => string.Equals(x.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
        if (!_store.LastLoadHeld && there) _list = fresh;
        var p = _list.Find(profile.Id);
        bool same = string.Equals(p.Id, Current.Id, StringComparison.OrdinalIgnoreCase);
        _log.Line($"profiles: {(same ? "staying" : "switching")} {Current.Name} -> {p.Name}{(p.Kids ? $" (kids: {p.Limits}, unrated {(_allowUnrated() ? "shown" : "hidden")})" : "")} ({why})");
        Current = p;
        Scope = Make(p);
        try
        {
            // Deleted at the desk meanwhile: in use until the list is asked for again, but not written back.
            if ((there || _store.LastLoadHeld) && !string.Equals(_list.Last, p.Id, StringComparison.OrdinalIgnoreCase))
            {
                _list = _list with { Last = p.Id };
                _store.Save(_list);
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { _log.Warn($"profiles: the last profile could not be saved: {ex.Message}"); }
        Changed?.Invoke();
    }

    /// <summary>Favourite for the profile in use (Everyone's go to the library instead: GameLibraryState).</summary>
    public void SetFavourite(string gameId, bool favourite)
    {
        if (Current.IsEveryone) return;
        Save(d => ProfileScope.WithFavourite(d, gameId, favourite), $"{gameId} favourite={favourite}");
    }

    /// <summary>A stretch of play under the profile in use (a game, or watching): its Continue row and its stats.</summary>
    public void Record(string kind, string key, DateTime startUtc, DateTime endUtc)
    {
        if (Current.IsEveryone || endUtc <= startUtc) return;
        Save(d => ProfileScope.WithSession(d, new ProfileSession(kind, key, startUtc, endUtc)), $"played {key} {(endUtc - startUtc).TotalMinutes:0} min");
    }

    private void Save(Func<ProfileData, ProfileData> change, string what)
    {
        // Its file was held when the profile was chosen: read it now, or this one change would
        // take the place of every favourite and hour in it.
        var now = Scope.Data;
        if (_data.HeldAtLoad(Current.Id) && _data.Load(Current.Id) is var read && !_data.HeldAtLoad(Current.Id)) now = read;
        var data = change(now);
        _data.Save(Current.Id, data);
        Scope = new ProfileScope(Current, data, _allowUnrated());
        _log.Line($"profiles: {Current.Name}: {what}");
    }

    private ProfileScope Make(UserProfile p) => p.IsEveryone ? ProfileScope.Everyone : new ProfileScope(p, _data.Load(p.Id), _allowUnrated());

    /// <summary>
    /// "Remove from Continue" for the profile in use: Everyone's go to the library's own store as
    /// before; another profile's are its own.
    /// </summary>
    public IContinueDismissals Dismissals(IContinueDismissals everyone) => new ProfileDismissals(this, everyone);

    private sealed class ProfileDismissals(ProfilesShell shell, IContinueDismissals everyone) : IContinueDismissals
    {
        public IReadOnlyDictionary<string, DateTime> All() => shell.Current.IsEveryone ? everyone.All() : shell.Scope.Data.Dismissed;

        public void Dismiss(string key, DateTime nowUtc)
        {
            if (shell.Current.IsEveryone) everyone.Dismiss(key, nowUtc);
            else shell.Save(d => ProfileScope.WithDismissed(d, key, nowUtc), $"{key} removed from Continue");
        }

        public void Forget(IEnumerable<string> keys)
        {
            if (shell.Current.IsEveryone) everyone.Forget(keys);
            else shell.Save(d => ProfileScope.WithoutDismissed(d, keys), "spent Continue removals forgotten");
        }
    }

    /// <summary>A reversible stand-in for DPAPI, only ever for profiles kept in memory (screenshots, tests).</summary>
    private sealed class MemoryProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => [.. plain.Select(b => (byte)(b ^ 0xA5))];
        public byte[] Unprotect(byte[] protectedBytes) => [.. protectedBytes.Select(b => (byte)(b ^ 0xA5))];
    }
}

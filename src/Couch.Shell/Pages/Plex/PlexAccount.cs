using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Core.Secrets;
using Couch.Media.Plex;
using Serilog;

namespace Couch.Shell.Pages.Plex;

/// <summary>
/// The Plex account on this PC: signing in with a code at plex.tv/link (Plex's PIN flow, so no
/// password ever passes through Maru), the token kept encrypted in the key store
/// (<see cref="ApiKeyNames.PlexToken"/>), the account's name, and the servers it can use, its own
/// and those shared with it. One per shell. <see cref="Changed"/> is raised through <c>post</c>
/// (the interface thread).
/// </summary>
public sealed class PlexAccount
{
    private readonly IApiKeys _keys;
    private readonly HttpClient _http;
    private readonly Action<Action> _post;
    private readonly ILogger _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public PlexAccount(IApiKeys keys, HttpClient http, string version, Action<Action> post, ILogger log, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _keys = keys;
        _http = http;
        _post = post;
        _log = log;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        string? id = keys.Get(ApiKeyNames.PlexClientId);
        if (id is null)
        {
            id = Guid.NewGuid().ToString("N");
            try { keys.Set(ApiKeyNames.PlexClientId, id); }
            catch (Exception ex) { log.Warn($"plex: this PC's id to Plex could not be kept ({ex.Message}); a new one each start until it can"); }
        }
        Identity = new PlexIdentity(id, version);
        Client = new PlexAccountClient(http, Identity);
    }

    /// <summary>The one for this shell, once made (PlexRoute.Account).</summary>
    public static PlexAccount? Current { get; internal set; }

    public PlexIdentity Identity { get; }
    public PlexAccountClient Client { get; }
    public HttpClient Http => _http;
    public ILogger Log => _log;

    /// <summary>A sign-in is kept on this PC (it may still turn out to be no longer good: <see cref="Problem"/>).</summary>
    public bool SignedIn => Token is not null;

    private string? Token => _keys.Get(ApiKeyNames.PlexToken);

    /// <summary>The account's name, once plex.tv has said it.</summary>
    public string? AccountName { get; private set; }

    /// <summary>The servers the account can use, its own first, then by name; empty until <see cref="RefreshAsync"/> has run.</summary>
    public IReadOnlyList<PlexServer> Servers { get; private set; } = [];

    /// <summary>Why the last look at plex.tv failed, in words for the screen, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>A look at plex.tv is running.</summary>
    public bool Refreshing { get; private set; }

    /// <summary>Signed in, but plex.tv has not said which servers there are (no internet when Maru started): worth asking again.</summary>
    public bool NeedsLook => SignedIn && !Refreshing && (Problem is not null || Servers.Count == 0);

    /// <summary>The account, its servers or the sign-in changed.</summary>
    public event Action? Changed;

    private Task? _refresh;
    private int _look; // which look at plex.tv counts: an answer for an earlier sign-in is dropped

    /// <summary>The account's name and servers from plex.tv. A sign-in plex.tv no longer accepts is forgotten.</summary>
    public Task RefreshAsync()
    {
        if (_refresh is { IsCompleted: false } running) return running;
        return _refresh = Refresh();
    }

    private async Task Refresh()
    {
        if (Token is not { } token) return;
        int mine = Interlocked.Increment(ref _look);
        _post(() => { if (mine != Volatile.Read(ref _look)) return; Refreshing = true; Changed?.Invoke(); });
        string? name = null;
        IReadOnlyList<PlexServer> servers = [];
        string? problem = null;
        bool signedOut = false;
        try
        {
            name = await Client.UserNameAsync(token).ConfigureAwait(false);
            servers = (await Client.ServersAsync(token).ConfigureAwait(false))
                .OrderBy(s => s.Owned ? 0 : 1).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            _log.Line($"plex: signed in; {servers.Count} server(s): {string.Join("; ", servers)}");
        }
        catch (PlexSignedOutException) when (mine != Volatile.Read(ref _look)) { }
        catch (PlexSignedOutException ex)
        {
            signedOut = true;
            problem = "Plex signed this PC out. Sign in again to see your servers.";
            _log.Warn($"plex: the sign-in is no longer accepted ({ex.Message}); it is forgotten");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or System.IO.IOException)
        {
            problem = "Plex could not be reached. Check the internet connection and try again.";
            _log.Warn($"plex: plex.tv could not be reached ({ex.GetType().Name}: {ex.Message})");
        }
        if (mine != Volatile.Read(ref _look))
        {
            _log.Line("plex: the answer was for the sign-in before this one; left");
            return;
        }
        if (signedOut) Forget();
        _post(() =>
        {
            if (mine != Volatile.Read(ref _look)) return;
            Refreshing = false;
            Problem = problem;
            if (problem is null) { AccountName = name; Servers = servers; }
            else if (signedOut) { AccountName = null; Servers = []; }
            Changed?.Invoke();
        });
    }

    /// <summary>A new code to type at plex.tv/link.</summary>
    public Task<PlexPin> StartSignInAsync(CancellationToken ct = default) => Client.CreatePinAsync(ct);

    /// <summary>How often plex.tv is asked whether the code was entered.</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Waits until the code was entered at plex.tv/link (true: the sign-in is kept and the servers
    /// are being read), the code ran out (false) or <paramref name="ct"/> was cancelled (the person left).
    /// </summary>
    public async Task<bool> WaitForLinkAsync(PlexPin pin, Func<DateTime> utcNow, CancellationToken ct)
    {
        _log.Line($"plex: sign-in code shown; waiting for it at {PlexPin.LinkPage}");
        while (!ct.IsCancellationRequested)
        {
            if (pin.ExpiresUtc is { } expires && utcNow() >= expires)
            {
                _log.Line("plex: the sign-in code ran out before it was entered");
                return false;
            }
            string? token = null;
            try { token = await Client.CheckPinAsync(pin, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or System.IO.IOException or PlexSignedOutException)
            {
                // A moment without the internet: ask again at the next turn.
                _log.Debug("{Line:l}", $"plex: the sign-in code could not be checked ({ex.GetType().Name}); asking again");
            }
            if (token is not null)
            {
                try { _keys.Set(ApiKeyNames.PlexToken, token); }
                catch (Exception ex)
                {
                    _log.Warn($"plex: the sign-in could not be kept ({ex.Message})");
                    throw;
                }
                _log.Line("plex: signed in (the token is kept encrypted for this Windows account)");
                DropRunningLook();
                _ = RefreshAsync();
                return true;
            }
            try { await _delay(PollEvery, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        _log.Line("plex: sign-in left before the code was entered");
        return false;
    }

    /// <summary>Forgets the sign-in on this PC (plex.tv still lists Maru under the account's devices until removed there).</summary>
    public void SignOut()
    {
        DropRunningLook();
        Refreshing = false;
        Forget();
        _log.Line("plex: signed out on this PC");
        AccountName = null;
        Servers = [];
        Problem = null;
        Changed?.Invoke();
    }

    /// <summary>Another sign-in from here on: a look still running would answer for the old one.</summary>
    private void DropRunningLook()
    {
        Interlocked.Increment(ref _look);
        _refresh = null;
    }

    private void Forget()
    {
        try { _keys.Set(ApiKeyNames.PlexToken, null); }
        catch (Exception ex) { _log.Warn($"plex: the sign-in could not be removed ({ex.Message})"); }
    }
}

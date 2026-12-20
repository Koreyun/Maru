using System.Net;
using System.Runtime.Versioning;
using Couch.Core.Ipc;
using Couch.Core.Link;
using Couch.Core.Logging;
using Couch.Core.Remote;
using Couch.Library.Data;
using Couch.Media.Data;
using Couch.Platform.Windows;
using Couch.Platform.Windows.Remote;

namespace Couch.Agent;

/// <summary>
/// The link with Ondol, the TV's home screen (Core Link/OndolLink). The agent
/// runs all day, so it answers the TV: games and films in progress (from library.db and
/// media.db, read only), their pictures, and "play this", which starts couch mode and has the
/// shell open it. The TV's remote presses come in here too, while the TV shows the PC, and go to
/// the shell as a controller's would. Pairing: the agent hands the TV this PC's address and a
/// fresh token over adb as a broadcast (nothing on screen), at start and at each couch start.
/// Off with setting OndolLink; a MARU_INSTANCE test copy listens on 127.0.0.1 only and never
/// pairs. Every call is logged; the token never is.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class OndolLinkHost : ILinkTarget, IDisposable
{
    public const string TvPackage = "com.maru.home";
    public const string TvReceiver = TvPackage + "/.LinkReceiver";

    private readonly AgentHost _host;
    private readonly ShellLink _link;
    private readonly LinkToken _token;
    private readonly string _data;
    private readonly SwitchedServer _server;
    private int _switching;
    private int _latest; // the newest ask from the TV (CouchThen: latest wins)
    private (DateTime At, IReadOnlyCollection<IPAddress> List) _addresses = (DateTime.MinValue, []);

    public OndolLinkHost(AgentHost host, ShellLink link)
    {
        _host = host;
        _link = link;
        _data = WindowsAppPaths.Create().DataDirectory;
        _token = new LinkToken(new Couch.Core.IO.PhysicalFileSystem(), Path.Combine(_data, LinkToken.FileName));
        _server = new SwitchedServer(Make, host.Log, "link", nameof(Couch.Core.Settings.CouchSettings.OndolLink), "maru-agent ondol allow");
        _server.Apply(host.Settings.OndolLink, host.Settings.OndolLinkPort);
        // Off the entering thread: Started runs under the session lock, and a slow or asleep TV's
        // adb (up to about 20 s) held the curtain and the sound on the desk, while a failure here
        // (a held token file) rolled the whole couch entry back.
        host.Session.Started += () => PairLater("couch mode started");
        PairLater("the agent started");
    }

    private static bool LoopbackOnly => Couch.Core.TestInstance.Active;

    private RemoteHttpServer Make(int port) =>
        new(LoopbackOnly ? RemoteHttpServer.LoopbackPrefix(port) : RemoteHttpServer.LanPrefix(port),
            new LinkApi(_token, this, port, OwnAddresses, _host.Log) { Refused = HealPairing }.Handle, _host.Log, "link");

    /// <summary>The settings now say on, off or another port; the TV is told where a new one is.</summary>
    public void Apply()
    {
        if (_server.Apply(_host.Settings.OndolLink, _host.Settings.OndolLinkPort))
            PairLater("the link's settings changed");
    }

    /// <summary>Pairs on a worker; a failure is logged (on a pool thread it would end the agent).</summary>
    private void PairLater(string why) => ThreadPool.QueueUserWorkItem(_ =>
    {
        // One at a time: two renewing the token at once could leave the TV with the older one.
        try { lock (_pairing) Pair(why); }
        catch (Exception ex) { _host.Log.Warn($"link: pairing the TV failed ({why}): {ex.Message}"); }
    });

    private readonly object _pairing = new();

    /// <summary>
    /// Hands the TV this PC's link address and a new token (adb broadcast to Ondol: nothing shows
    /// on the TV). Skipped in desk simulation, a test copy, with TV control off or no TV address.
    /// </summary>
    public bool Pair(string why) => _server.Port is { } port && PairTv(_host, why, port);

    /// <summary>The pairing itself (also the CLI's "maru-agent ondol pair"): the running agent reads the token file on every call.</summary>
    public static bool PairTv(AgentHost _host, string why, int? port = null)
    {
        if (LoopbackOnly || _host.DeskSimulation) return false;
        var _token = new LinkToken(new Couch.Core.IO.PhysicalFileSystem(), Path.Combine(WindowsAppPaths.Create().DataDirectory, LinkToken.FileName));
        if (!_host.Settings.TvControl) { _host.Log.Line($"link: not pairing the TV ({why}): TV control is off"); return false; }
        // Ondol is an Android TV app, paired over adb: nothing to pair on an LG (and no adb timeout to wait out).
        if (_host.TvDriver.Name != Couch.Tv.TvDrivers.AndroidTv) { _host.Log.Line($"link: not pairing the TV ({why}): Ondol runs on Android TVs only (TvBrand {_host.Settings.TvBrand})"); return false; }
        string? tv = _host.TvAddress.Read().Address;
        string? url = WindowsRemoteNetwork.PageUrl(port ?? _host.Settings.OndolLinkPort);
        if (string.IsNullOrEmpty(tv) || url is null) { _host.Log.Line($"link: not pairing the TV ({why}): {(url is null ? "no home network" : "no TV address")}"); return false; }
        string token = _token.Renew(DateTime.UtcNow);
        var r = _host.Adb.Shell(tv, $"am broadcast -n {TvReceiver} --es maru_url {url.TrimEnd('/')} --es maru_token {token}", TimeSpan.FromSeconds(10));
        bool ok = r.Output?.Contains("Broadcast completed", StringComparison.Ordinal) == true;
        _host.Log.Line($"link: paired the TV at {tv} ({why}): {(ok ? "Ondol has the address " + url : "the TV did not answer (" + (r.Output ?? "").Trim().Split('\n')[0] + ")")}");
        return ok;
    }

    private long _lastHeal;

    /// <summary>
    /// The TV called with a token that is no longer good: it missed a pairing (asleep or offline
    /// when Maru paired at a couch start). Pair it again, at most once every two minutes, so Ondol
    /// shows the PC's games again without waiting for the next couch start.
    /// </summary>
    private void HealPairing(string caller)
    {
        string? tv = _host.TvAddress.Read().Address;
        if (!LinkCaller.NeedsLookup(tv)) { if (LinkCaller.IsTv(tv, caller, _ => [])) Heal(); return; }
        // Saved by its name: the network says which address that is, off the request's thread and one at a time.
        if (Interlocked.Exchange(ref _lookingUp, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { if (LinkCaller.IsTv(tv, caller, Dns.GetHostAddresses)) Heal(); }
            catch (Exception ex) { _host.Log.Line($"link: {tv} could not be looked up to tell whether {caller} is the TV: {ex.Message}"); }
            finally { Volatile.Write(ref _lookingUp, 0); }
        });
    }

    private int _lookingUp;

    private void Heal()
    {
        long now = Environment.TickCount64, last = Interlocked.Read(ref _lastHeal);
        if (last != 0 && now - last < 120_000) return;
        if (Interlocked.CompareExchange(ref _lastHeal, now, last) != last) return;
        new Thread(() =>
        {
            try { lock (_pairing) Pair("the TV used an old token"); }
            catch (Exception ex) { _host.Log.Warn($"link: pairing again failed: {ex.Message}"); }
        }) { IsBackground = true, Name = "link: pair again" }.Start();
    }

    private IReadOnlyCollection<IPAddress> OwnAddresses()
    {
        var now = DateTime.UtcNow;
        if (now - _addresses.At > TimeSpan.FromSeconds(30)) _addresses = (now, WindowsRemoteNetwork.OwnAddresses());
        return _addresses.List;
    }

    // ---- ILinkTarget ----

    public IReadOnlyList<LinkItem> Shelf()
    {
        // The TV shows Ondol: a loading screen waits ready, so a pick there starts couch mode sooner.
        if (_host.Live && !_host.DeskSimulation && _host.Settings.KeepLoadingScreenReady && !_host.State.Load().Couch)
            Couch.Agent.Curtain.CurtainProcess.StartStandby(_host.Log);
        // And Maru's own files read into memory (at most every 30 min), so a cold start is a warm one.
        if (_host.Settings.KeepLoadingScreenReady) ShellPrewarm.Maybe(_host);
        var games = new List<LinkItem>();
        try
        {
            var lib = new SqliteGameLibrary(Path.Combine(_data, SqliteGameLibrary.FileName), _host.Log);
            foreach (var g in lib.All().Where(g => !g.IsHidden && g.Installed && g.LastPlayedUtc is not null)
                         .OrderByDescending(g => g.LastPlayedUtc).Take(LinkShelf.MaxGames))
            {
                string detail = g.PlayTime >= TimeSpan.FromHours(1) ? $"{(int)g.PlayTime.TotalHours} hr played" : "Played lately";
                games.Add(new LinkItem("game", g.Id, g.Name, detail, 0, g.LastPlayedUtc!.Value, Art(g.Artwork.Hero ?? g.Artwork.Cover) is not null));
            }
        }
        catch (Exception ex) { _host.Log.Warn($"link: games could not be read: {ex.Message}"); }

        var media = new List<LinkItem>();
        try
        {
            using var db = MediaDatabase.Open(MediaDatabase.DefaultPath(WindowsAppPaths.Create()), _host.Log);
            var states = db.PlayStates();
            var films = db.Films().ToDictionary(f => f.Id);
            foreach (var (fileId, st) in states)
            {
                if (st.ResumeSeconds is not { } at || st.DurationSeconds is not { } dur || dur <= 0 || st.LastPlayedUtc is null) continue;
                double progress = at / dur;
                var file = db.FileById(fileId);
                if (file?.FilmId is { } filmId && films.TryGetValue(filmId, out var film))
                    media.Add(new LinkItem("film", fileId.ToString(), film.Title, Left(dur - at), progress, st.LastPlayedUtc.Value, Art(film.Fanart ?? film.Poster) is not null));
            }
            foreach (var show in db.Shows())
            {
                foreach (var ep in db.Episodes(show.Id))
                {
                    if (ep.FileId is not { } fid || !states.TryGetValue(fid, out var st)) continue;
                    if (st.ResumeSeconds is not { } at || st.DurationSeconds is not { } dur || dur <= 0 || st.LastPlayedUtc is null) continue;
                    media.Add(new LinkItem("episode", fid.ToString(), show.Title, $"S{ep.Season} E{ep.Number} · {Left(dur - at)}", at / dur, st.LastPlayedUtc.Value, Art(ep.Thumb ?? show.Fanart ?? show.Poster) is not null));
                }
            }
        }
        catch (Exception ex) { _host.Log.Warn($"link: films could not be read: {ex.Message}"); }
        return LinkShelf.Order(games, media);
    }

    private static string Left(double seconds)
    {
        int min = Math.Max(1, (int)Math.Round(seconds / 60));
        return min < 60 ? $"{min} min left" : $"{min / 60} hr {min % 60} min left";
    }

    // ---- your own captures for Ondol's screensaver ----

    private Dictionary<string, string> _captureFiles = new(StringComparer.Ordinal);

    /// <summary>
    /// The person's captures as the screensaver shows them (Core ArtCaptures: "On this day" first, a
    /// few a game), from the same folders as Maru's game pages. Read only; each is named by a short
    /// hash of its path, so no file name or folder goes to the TV.
    /// </summary>
    public IReadOnlyList<LinkCapture> Captures()
    {
        try
        {
            var lib = new SqliteGameLibrary(Path.Combine(_data, SqliteGameLibrary.FileName), _host.Log);
            // Everyone's library (lib.All(), not hidden, installed), not a profile's: the TV's screensaver
            // has no profile (as the link's shelf). One walk of the folders for all the games.
            var found = Couch.Library.Games.GameCaptures.FindTakenAll(lib.All().Where(g => !g.IsHidden && g.Installed), CaptureFolders())
                .Select(x => new Couch.Core.Idle.ArtCapture(x.Game.Name, x.Path, x.TakenUtc)).ToList();
            var picks = Couch.Core.Idle.ArtCaptures.Pick(found, DateTime.Now, t => t.ToLocalTime());
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var items = new List<LinkCapture>();
            foreach (var p in picks)
            {
                string id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(p.Capture.Path)))[..16].ToLowerInvariant();
                files[id] = p.Capture.Path;
                items.Add(new LinkCapture(id, p.Caption));
            }
            _captureFiles = files;
            PruneTvCopies(files.Keys);
            _host.Log.Line($"link: {items.Count} of your captures for the TV's screensaver");
            return items;
        }
        catch (Exception ex) { _host.Log.Warn($"link: captures unreadable: {ex.Message}"); return []; }
    }

    /// <summary>A capture at TV size: a 1920-wide JPEG made once in cache\link-captures (never larger than the original).</summary>
    public string? CapturePath(string id)
    {
        if (!_captureFiles.TryGetValue(id, out var original) || !File.Exists(original)) return null;
        try
        {
            string dir = Path.Combine(_data, "cache", "link-captures");
            string tv = Path.Combine(dir, id + ".jpg");
            if (File.Exists(tv) && File.GetLastWriteTimeUtc(tv) >= File.GetLastWriteTimeUtc(original)) return tv;
            Directory.CreateDirectory(dir);
            // Made beside it, then moved into place: two asks at once never read a half-written file.
            string temp = Path.Combine(dir, $"{id}.{Environment.CurrentManagedThreadId}.{Guid.NewGuid():N}.tmp");
            using (var src = System.Drawing.Image.FromFile(original))
            {
                double scale = Math.Min(1.0, 1920.0 / src.Width);
                int w = Math.Max(1, (int)(src.Width * scale)), h = Math.Max(1, (int)(src.Height * scale));
                using var bmp = new System.Drawing.Bitmap(w, h);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(src, 0, 0, w, h);
                }
                var jpeg = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
                using var options = new System.Drawing.Imaging.EncoderParameters(1);
                options.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                bmp.Save(temp, jpeg, options);
            }
            try { File.Move(temp, tv, overwrite: true); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return tv;
        }
        catch (Exception ex) { _host.Log.Warn($"link: a capture could not be made TV-size: {ex.Message}"); return null; }
    }

    /// <summary>The TV-size copies of captures no longer offered go (and any temp file left behind).</summary>
    private void PruneTvCopies(IEnumerable<string> keep)
    {
        try
        {
            string dir = Path.Combine(_data, "cache", "link-captures");
            if (!Directory.Exists(dir)) return;
            var wanted = new HashSet<string>(keep, StringComparer.Ordinal);
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                string id = Path.GetFileName(f).Split('.')[0];
                bool stale = !wanted.Contains(id) || (f.EndsWith(".tmp", StringComparison.Ordinal) && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddMinutes(-5));
                if (stale) { try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
        }
        catch (Exception ex) { _host.Log.Warn($"link: tidying the TV-size captures failed: {ex.Message}"); }
    }

    private static Couch.Library.Games.CaptureFolders CaptureFolders()
    {
        string? steam = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string;
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return new(string.IsNullOrWhiteSpace(steam) ? null : steam.Replace('/', Path.DirectorySeparatorChar), videos.Length > 0 ? videos : null);
    }

    public string? ArtPath(string kind, string id)
    {
        try
        {
            if (kind == "game")
            {
                var lib = new SqliteGameLibrary(Path.Combine(_data, SqliteGameLibrary.FileName), _host.Log);
                var g = lib.Find(id);
                return g is null ? null : Art(g.Artwork.Hero ?? g.Artwork.Cover);
            }
            if (!long.TryParse(id, out long fileId)) return null;
            using var db = MediaDatabase.Open(MediaDatabase.DefaultPath(WindowsAppPaths.Create()), _host.Log);
            var file = db.FileById(fileId);
            if (file?.FilmId is { } filmId)
            {
                var film = db.Films().FirstOrDefault(f => f.Id == filmId);
                return film is null ? null : Art(film.Fanart ?? film.Poster);
            }
            foreach (var show in db.Shows())
                if (db.Episodes(show.Id).FirstOrDefault(e => e.FileId == fileId) is { } ep)
                    return Art(ep.Thumb ?? show.Fanart ?? show.Poster);
        }
        catch (Exception ex) { _host.Log.Warn($"link: picture for {kind} {id}: {ex.Message}"); }
        return null;
    }

    /// <summary>A local picture file for an artwork value: the file itself, or TMDB's cached copy.</summary>
    private string? Art(string? source)
    {
        if (string.IsNullOrEmpty(source)) return null;
        if (Couch.Media.Metadata.TmdbArtworkCache.IsCacheable(source))
        {
            var cache = new Couch.Media.Metadata.TmdbArtworkCache(Path.Combine(_data, "cache", "tmdb"), _host.Log);
            string p = cache.PathFor(source);
            return File.Exists(p) ? p : null;
        }
        return File.Exists(source) ? source : null;
    }

    public bool Play(string kind, string id)
    {
        if (kind == "game")
        {
            var lib = new SqliteGameLibrary(Path.Combine(_data, SqliteGameLibrary.FileName), _host.Log);
            if (lib.Find(id) is null) return false;
        }
        CouchThen($"the TV: play {kind} {id}", () => _link.Tell(new OpenItem(kind, id)));
        return true;
    }

    public void OpenMaru() => CouchThen("the TV: open Maru", null);

    /// <summary>How long a request from the TV waits for couch mode to finish ending before it starts again.</summary>
    private const int LeaveWaitSeconds = 30;

    /// <summary>Couch mode (unless it is on), then, once the shell is connected, the next step.</summary>
    private void CouchThen(string what, Action? then)
    {
        // Latest wins: two asks close together (Sinners, then at once another film) used to drop
        // the second while the first was still starting couch mode, and the TV's cover named the
        // second while the first opened. Each ask is numbered; only the newest opens its item.
        int me = Interlocked.Increment(ref _latest);
        new Thread(() =>
        {
            try
            {
                bool inCouch = _host.State.Load().Couch;
                if (inCouch && !_link.IsShellConnected && _link.Requests?.RunningGame is null)
                {
                    // "Return home" was just chosen: the TV is already on Ondol, and couch mode is
                    // still putting the desk back (5 to 16 s, the state says couch until the end).
                    // Bringing the TV back to the PC then showed the desk being restored, and the
                    // item never opened (no shell). Wait for the desk, then start couch mode again.
                    _host.Log.Line($"{what}: couch mode is still ending; starting again once the desk is back");
                    var ending = DateTime.UtcNow.AddSeconds(LeaveWaitSeconds);
                    while (DateTime.UtcNow < ending && _host.State.Load().Couch && !_link.IsShellConnected) Thread.Sleep(200);
                    inCouch = _host.State.Load().Couch;
                    _host.Log.Line($"{what}: after waiting: {(inCouch ? (_link.IsShellConnected ? "a shell is connected; carrying on in couch mode" : "still in couch mode with no shell") : "at the desk; starting couch mode")}");
                }
                if (!inCouch)
                {
                    if (!_host.Setup.Allows(what, _host.Log)) return;
                    if (Interlocked.Exchange(ref _switching, 1) == 1)
                        _host.Log.Line($"{what}: a switch is already running; this ask follows it (the newest one opens)");
                    else
                    {
                        _host.Log.Line($"{what} -> couch");
                        var session = new Thread(() =>
                        {
                            try { _host.Couch(); }
                            catch (Exception ex) { _host.Log.Warn($"{what}: failed: {ex.Message}"); }
                            finally { Interlocked.Exchange(ref _switching, 0); }
                        }) { IsBackground = true, Name = "couch session (the TV)" };
                        session.Start();
                    }
                }
                else
                {
                    // Maru is already running, but Home on the TV's remote took the TV back to Ondol:
                    // switch the TV to the PC again (as couch start does), then bring Maru forward.
                    if (_host.Settings.TvControl) _host.Ports.Tv.WakeAndShowPc();
                    if (_link.Requests?.RunningGame is { } running)
                    {
                        // A game is still running (Home on the remote only switched the TV away): go back
                        // to it as it was. Bringing Maru over it, or opening something else, would leave
                        // the game behind the shell and confuse which one has the TV.
                        _host.Log.Line($"{what}: {running} is still running; the TV switched back to the PC and the game keeps the front");
                        return;
                    }
                    _link.Show();
                    _host.Log.Line($"{what}: couch mode is already on; the TV switched back to the PC");
                }
                if (then is null) return;
                var deadline = DateTime.UtcNow.AddSeconds(60);
                while (!_link.IsShellConnected && DateTime.UtcNow < deadline) Thread.Sleep(250);
                if (!_link.IsShellConnected) { _host.Log.Warn($"{what}: Maru did not open within 60 s"); return; }
                if (me != Volatile.Read(ref _latest)) { _host.Log.Line($"{what}: the TV asked for something newer meanwhile; this one is not opened"); return; }
                // At once: the shell opens it after Home's first frame, and a film once its library
                // is open (ShellHost, OpenItem). The 1.5 s wait that stood here held every play
                // from the TV back for nothing.
                then();
            }
            catch (Exception ex) { _host.Log.Warn($"{what}: failed: {ex.Message}"); }
        }) { IsBackground = true, Name = "link: " + what }.Start();
    }

    /// <summary>The TV left the PC for one of its own apps: the shell pauses a playing film (TvLeftPc).</summary>
    public void TvLeft(string to)
    {
        if (!_link.IsShellConnected) { _host.Log.Line($"link: the TV left the PC for {to}; no shell to tell"); return; }
        _link.Tell(new TvLeftPc($"the TV went to {to}"));
    }

    public RemoteDelivery Press(RemoteButton button)
    {
        if (!_link.IsShellConnected) return RemoteDelivery.NoShell;
        _link.Tell(new RemotePress(RemoteButtons.Name(button)));
        return RemoteDelivery.Sent;
    }

    public Couch.Core.Link.LinkState State() => new(_host.State.Load().Couch, _link.IsShellConnected);

    private (DateTime At, string? Mac) _wake = (DateTime.MinValue, null);

    /// <summary>
    /// The card that holds the address the TV was paired with (WindowsRemoteNetwork.PageUrl), for
    /// Ondol's Wake-on-LAN. Read only (nothing about the card is changed), looked up at most every
    /// 5 minutes. Whether the card wakes the PC is its own setting ("Wake on Magic Packet"; Maru
    /// never changes it).
    /// </summary>
    public string? WakeAddress()
    {
        var now = DateTime.UtcNow;
        if (now - _wake.At < TimeSpan.FromMinutes(5)) return _wake.Mac;
        string? mac = null;
        try
        {
            if (WindowsRemoteNetwork.PageUrl(_host.Settings.OndolLinkPort) is { } url
                && IPAddress.TryParse(new Uri(url).Host, out var ip))
            {
                foreach (var card in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    if (card.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(ip)))
                    {
                        mac = LinkWake.Format(card.GetPhysicalAddress().GetAddressBytes());
                        break;
                    }
            }
        }
        catch (Exception ex) { _host.Log.Warn($"link: the card's address for waking the PC is unreadable: {ex.Message}"); }
        if (mac != _wake.Mac) _host.Log.Line($"link: Ondol can wake this PC at {mac ?? "no known card"} (Wake-on-LAN)");
        _wake = (now, mac);
        return mac;
    }

    public void Dispose() => _server.Dispose();
}

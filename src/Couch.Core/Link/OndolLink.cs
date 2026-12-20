using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Remote;
using Serilog;

namespace Couch.Core.Link;

/// <summary>One thing in progress on the PC, as Ondol's Continue watching shows it.</summary>
/// <param name="Kind">game, film or episode</param>
/// <param name="Id">the game's id, or the media file's id</param>
/// <param name="Progress">0 to 1 for films and episodes; 0 for games (none is known)</param>
public sealed record LinkItem(string Kind, string Id, string Title, string? Detail, double Progress, DateTime LastUtc, bool HasArt);

/// <summary>One of the person's own captures for Ondol's screensaver: its id for /link/capture, and its caption.</summary>
public sealed record LinkCapture(string Id, string Caption);

/// <summary>Whether a couch session is running, as the TV asks before it opens anything.</summary>
public sealed record LinkState(bool InCouch, bool ShellConnected);

/// <summary>What the link drives: the agent fills it in (games, films, couch mode, the shell's presses).</summary>
public interface ILinkTarget
{
    IReadOnlyList<LinkItem> Shelf();

    /// <summary>The picture file for an item (Maru's chosen cover or poster), or null.</summary>
    string? ArtPath(string kind, string id);

    /// <summary>Starts couch mode, then opens this game or film in Maru. False if it does not know it.</summary>
    bool Play(string kind, string id);

    /// <summary>Starts couch mode on Maru's own home (the Maru tile on the TV).</summary>
    void OpenMaru();

    /// <summary>A TV remote press, while the TV shows the PC: to the shell as a controller press.</summary>
    RemoteDelivery Press(RemoteButton button);

    /// <summary>The TV left the PC's input for one of its own apps (the remote's Home button): a playing film pauses.</summary>
    void TvLeft(string to) { }

    LinkState State();

    /// <summary>
    /// The PC's network card address ("02:00:5E:10:00:01"), sent with the shelf so Ondol can wake
    /// a sleeping PC with one magic packet; null when unknown.
    /// </summary>
    string? WakeAddress() => null;

    /// <summary>
    /// The person's own captures for Ondol's screensaver:
    /// "On this day" first. Empty where there are none.
    /// </summary>
    IReadOnlyList<LinkCapture> Captures() => [];

    /// <summary>A capture as a TV-size picture file (made once, kept on the PC), or null.</summary>
    string? CapturePath(string id) => null;
}

/// <summary>Wake-on-LAN's side of the link: the address in the one form Ondol reads.</summary>
public static class LinkWake
{
    /// <summary>Six bytes as "02:00:5E:10:00:01"; null for anything that is not a usable card address (empty, all zeros, a broadcast).</summary>
    public static string? Format(byte[]? mac)
    {
        if (mac is not { Length: 6 } || mac.All(b => b == 0) || mac.All(b => b == 0xFF) || (mac[0] & 1) == 1) return null;
        return string.Join(":", mac.Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
    }
}

/// <summary>Whether a caller is the TV Maru has saved, by address or by its network name.</summary>
public static class LinkCaller
{
    /// <param name="savedTv">The saved TV address: "192.168.1.50:5555", or a name ("living-room-tv:5555").</param>
    /// <param name="caller">The caller's IP address.</param>
    /// <param name="resolve">A name's addresses (asks the network, so only for a name).</param>
    public static bool IsTv(string? savedTv, string caller, Func<string, IReadOnlyCollection<IPAddress>> resolve)
    {
        if (string.IsNullOrWhiteSpace(savedTv) || !IPAddress.TryParse(caller, out var from)) return false;
        string host = savedTv.Trim().Split(':')[0];
        return IPAddress.TryParse(host, out var saved) ? Plain(saved).Equals(Plain(from)) : resolve(host).Any(a => Plain(a).Equals(Plain(from)));
    }

    /// <summary>True when telling needs the network (the TV is saved by name).</summary>
    public static bool NeedsLookup(string? savedTv) => !string.IsNullOrWhiteSpace(savedTv) && !IPAddress.TryParse(savedTv.Trim().Split(':')[0], out _);

    private static IPAddress Plain(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
}

/// <summary>
/// The paired TV's token (Ondol, the TV's home screen). One TV: pairing again replaces it. Kept as
/// a SHA-256 hash in ondol-link.json, as the phone remote keeps its phones; the token itself is
/// only ever handed to the TV over adb, never written to the log.
/// </summary>
public sealed class LinkToken(IFileSystem files, string path)
{
    public const string FileName = "ondol-link.json";

    private sealed record Saved(string Hash, DateTime PairedUtc, string? PreviousHash = null);

    /// <summary>
    /// How long the token before a renewal still works. Maru pairs again at every couch start, and
    /// Ondol may be mid-request with the old one (a key, a picture) until the new one reaches it:
    /// those got "not paired" for a moment.
    /// </summary>
    public static readonly TimeSpan PreviousGrace = TimeSpan.FromMinutes(2);

    /// <summary>The clock (tests set it).</summary>
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>A fresh token for the TV; the old one keeps working for PreviousGrace, then stops.</summary>
    public string Renew(DateTime nowUtc)
    {
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        string? previous = Load()?.Hash;
        files.WriteAllText(path, JsonSerializer.Serialize(new Saved(HashOf(token), nowUtc, previous)));
        return token;
    }

    public bool Matches(string? token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        var saved = Load();
        if (saved is null) return false;
        var hash = Encoding.ASCII.GetBytes(HashOf(token));
        if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(saved.Hash), hash)) return true;
        return saved.PreviousHash is { } old && UtcNow() - saved.PairedUtc < PreviousGrace
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(old), hash);
    }

    private Saved? Load()
    {
        if (!files.FileExists(path)) return null;
        try { return JsonSerializer.Deserialize<Saved>(files.ReadAllText(path)); }
        catch (JsonException) { return null; }
    }

    public static string HashOf(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>
/// The link between Maru's agent and Ondol, the TV's home screen, with no
/// network in it, so every rule is tested in-process. JSON for an app, not a page:
///   GET  /link/state            couch mode on? Maru on screen?
///   GET  /link/shelf            games and films in progress, newest first
///   GET  /link/art?kind=&amp;id=    the item's picture (image bytes; the token may come as t=, for an image loader)
///   POST /link/play             {"kind":"game","id":"..."}: couch mode, straight into it
///   POST /link/open             couch mode on Maru's home
///   POST /link/key              {"key":"up"}: a TV remote press while the TV shows the PC
/// The token comes as "Authorization: Bearer ...". Requests must name this PC by IP address
/// (RemoteNetwork.IsOwnHost: no DNS rebinding). Every call is logged; no token ever is.
/// </summary>
public sealed class LinkApi(LinkToken token, ILinkTarget target, int port, Func<IReadOnlyCollection<IPAddress>> ownAddresses, ILogger log)
{
    public const int DefaultPort = 8766;
    private const int MaxBody = 2048;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Remote presses the link takes: the D-pad, select and back; the TV keeps Home, volume and power.</summary>
    public static readonly IReadOnlyDictionary<string, RemoteButton> Keys = new Dictionary<string, RemoteButton>(StringComparer.OrdinalIgnoreCase)
    {
        ["up"] = RemoteButton.Up, ["down"] = RemoteButton.Down, ["left"] = RemoteButton.Left, ["right"] = RemoteButton.Right,
        ["ok"] = RemoteButton.A, ["back"] = RemoteButton.B, ["menu"] = RemoteButton.Menu,
    };

    /// <summary>
    /// A refused call, with the caller's address: the agent pairs the TV again when it is the TV
    /// (a pairing broadcast it missed, in standby or offline, left it with an old token).
    /// </summary>
    public Action<string>? Refused { get; init; }

    public RemoteResponse Handle(RemoteRequest r)
    {
        string? query = r.Query, bearer = r.Bearer;
        if (!RemoteNetwork.IsOwnHost(r.Host, port, ownAddresses())) return Text(421, "Use this PC's address.");
        string path = r.Path.TrimEnd('/');
        string? tok = bearer ?? (path is "/link/art" or "/link/capture" ? QueryValue(query, "t") : null);
        if (!token.Matches(tok))
        {
            log.Line($"link: {r.Method} {path} from {r.ClientAddress} refused (not paired)");
            try { Refused?.Invoke(r.ClientAddress); } catch (Exception ex) { log.Warn($"link: after a refusal: {ex.Message}"); }
            return Text(401, "This TV is not paired. Maru pairs it when the TV is set up.");
        }
        if (r.Body.Length > MaxBody) return Text(413, "Too much.");
        switch (r.Method, path)
        {
            case ("GET", "/link/state"):
                return Ok(target.State());
            case ("GET", "/link/shelf"):
            {
                var shelf = target.Shelf();
                log.Line($"link: shelf for {r.ClientAddress}: {shelf.Count} item(s)");
                return Ok(new { items = shelf, mac = target.WakeAddress() });
            }
            case ("GET", "/link/art"):
            {
                string? kind = QueryValue(query, "kind"), id = QueryValue(query, "id");
                if (kind is null || id is null) return Text(400, "kind and id");
                return target.ArtPath(kind, id) is { } file
                    ? new RemoteResponse(200, ImageType(file), "") { FilePath = file }
                    : Text(404, "No picture.");
            }
            case ("GET", "/link/captures"):
                return Ok(new { items = target.Captures() });
            case ("GET", "/link/capture"):
            {
                string? id = QueryValue(query, "id");
                if (id is null) return Text(400, "id");
                return target.CapturePath(id) is { } file
                    ? new RemoteResponse(200, ImageType(file), "") { FilePath = file }
                    : Text(404, "No picture.");
            }
            case ("POST", "/link/play"):
            {
                string? kind = Field(r.Body, "kind"), id = Field(r.Body, "id");
                if (kind is not ("game" or "film" or "episode") || !UsableId(kind, id)) return Text(400, "kind is game, film or episode; id is needed");
                log.Line($"link: the TV asks to play {kind} {id}");
                return target.Play(kind, id) ? Ok(new { ok = true }) : Text(404, "Maru doesn't know that one.");
            }
            case ("POST", "/link/open"):
                log.Line("link: the TV asks for Maru");
                target.OpenMaru();
                return Ok(new { ok = true });
            case ("POST", "/link/away"):
            {
                // Ondol saw the TV leave the PC's input (its Home button, an app opened), once each time.
                string to = Field(r.Body, "to") is { Length: > 0 and <= 120 } t && !t.Any(char.IsControl) ? t : "another app";
                log.Line($"link: the TV left the PC for {to}");
                target.TvLeft(to);
                return Ok(new { ok = true });
            }
            case ("POST", "/link/key"):
            {
                string? key = Field(r.Body, "key");
                if (key is null || !Keys.TryGetValue(key, out var button)) return Text(400, "key is up, down, left, right, ok, back or menu");
                return target.Press(button) == RemoteDelivery.Sent ? Ok(new { ok = true }) : Text(409, "Maru isn't on screen.");
            }
            default:
                return Text(404, "Not here.");
        }
    }

    /// <summary>Longest id the TV may send (a game's id is its store and store id, or its folder).</summary>
    public const int MaxId = 300;

    /// <summary>
    /// An id worth acting on: a film or episode is a media file's number (the agent would start couch
    /// mode for any other text and then open nothing); no id carries a line break or other control
    /// character into the log, and none is longer than <see cref="MaxId"/>.
    /// </summary>
    public static bool UsableId(string kind, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id) =>
        id is { Length: > 0 and <= MaxId } && !id.Any(char.IsControl)
        && (kind == "game" || long.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _));

    private static string ImageType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".webp" => "image/webp", ".gif" => "image/gif", _ => "image/jpeg",
    };

    private static RemoteResponse Ok(object o) => new(200, "application/json", JsonSerializer.Serialize(o, Json));
    private static RemoteResponse Text(int status, string s) => new(status, "text/plain; charset=utf-8", s);

    public static string? Field(string body, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    public static string? QueryValue(string? query, string name)
    {
        if (string.IsNullOrEmpty(query)) return null;
        foreach (var part in query.TrimStart('?').Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq > 0 && part[..eq] == name) return Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' ')); // form-encoded spaces too
        }
        return null;
    }
}

/// <summary>Which things in progress the TV sees: games played lately and films or episodes stopped part-way, newest first.</summary>
public static class LinkShelf
{
    /// <summary>Ondol's Continue playing page holds two rows of four.</summary>
    public const int MaxGames = 8;

    /// <summary>Films and episodes, for Ondol's Continue watching row.</summary>
    public const int MaxMedia = 10;

    /// <summary>Watched to here or further is finished, not in progress (as Maru's own Continue row).</summary>
    public const double Finished = 0.95;

    public static IReadOnlyList<LinkItem> Order(IEnumerable<LinkItem> games, IEnumerable<LinkItem> media) =>
        [.. games.OrderByDescending(g => g.LastUtc).Take(MaxGames)
            .Concat(media.Where(m => m.Progress > 0 && m.Progress < Finished).OrderByDescending(m => m.LastUtc).Take(MaxMedia))
            .OrderByDescending(i => i.LastUtc)];
}

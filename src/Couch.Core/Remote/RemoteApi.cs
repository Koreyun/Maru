using System.Net;
using System.Text.Json;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Remote;

/// <summary>One HTTP request as the remote sees it (the server fills it in; tests make their own).</summary>
public sealed record RemoteRequest(string Method, string Path, string? Host, string Body, string ClientAddress)
{
    public string? Origin { get; init; }
    public string? Cookie { get; init; }
    public string? UserAgent { get; init; }

    /// <summary>The X-Maru-Remote header: the page's own scripts send it; a form or link from another site cannot.</summary>
    public string? RemoteHeader { get; init; }

    /// <summary>The query string ("?a=b"), for the Ondol link's picture requests.</summary>
    public string? Query { get; init; }

    /// <summary>The token from "Authorization: Bearer ..." (the Ondol link; the phone remote uses its cookie).</summary>
    public string? Bearer { get; init; }
}

/// <summary>The answer: status, type, body, and the cookie to set (pairing only).</summary>
public sealed record RemoteResponse(int Status, string ContentType, string Body)
{
    public string? SetCookie { get; init; }

    /// <summary>Send this file's bytes as the body (a picture for the Ondol link), instead of Body.</summary>
    public string? FilePath { get; init; }

    /// <summary>Headers every answer carries: nothing cached, sniffed, framed or loaded from elsewhere.</summary>
    public static IReadOnlyList<(string Name, string Value)> SecurityHeaders { get; } =
    [
        ("Cache-Control", "no-store"),
        ("X-Content-Type-Options", "nosniff"),
        ("X-Frame-Options", "DENY"),
        ("Referrer-Policy", "no-referrer"),
        ("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; form-action 'self'; frame-ancestors 'none'"),
    ];
}

/// <summary>Whether a press or text reached the shell.</summary>
public enum RemoteDelivery
{
    Sent,

    /// <summary>No shell is connected (Maru is not open on the TV): nothing was done.</summary>
    NoShell,
}

/// <summary>What the remote drives: the agent passes presses and text to the shell over the pipe.</summary>
public interface IRemoteTarget
{
    bool ShellConnected { get; }

    /// <summary>The TV's own volume applies now (as the shell last said): the page shows its volume buttons.</summary>
    bool VolumeOnTv { get; }

    RemoteDelivery Press(RemoteButton button);

    RemoteDelivery Type(string text);

    /// <summary>A phone has just paired (the TV closes its pairing dialog and says so).</summary>
    void Paired(PairedPhone phone);
}

/// <summary>
/// The phone remote's whole HTTP surface, with no network in
/// it, so every rule is tested in-process:
///   GET  /            the remote for a paired phone, else the pairing page
///   POST /api/pair    {"code":"123456"}: sets the token cookie
///   POST /api/press   {"button":"up"}: one of RemoteButton, nothing else
///   POST /api/text    {"text":"..."}: typed into a search or keyboard field
///   GET  /api/state   whether Maru is on the TV
/// Everything else is 404. Without a valid token only the pairing page and /api/pair answer.
/// Requests must name this PC by IP address (RemoteNetwork.IsOwnHost: no DNS rebinding); POSTs
/// from another site's page are refused (Origin, and the X-Maru-Remote header a form cannot
/// send); the cookie is HttpOnly and SameSite=Strict. Pairing and removal are logged, never a
/// token.
/// </summary>
public sealed class RemoteApi(RemotePairing pairing, PairedPhones phones, IRemoteTarget target, int port,
    Func<IReadOnlyCollection<IPAddress>> ownAddresses, ILogger log, Func<string>? accent = null)
{
    public const string CookieName = "maru_remote";

    /// <summary>The token cookie lasts this long (browsers cap cookies at 400 days); removing the phone in Settings ends it sooner.</summary>
    public static readonly TimeSpan CookieLifetime = TimeSpan.FromDays(400);

    /// <summary>The largest body a request may send (a button name, a code or a few words).</summary>
    public const int MaxBody = 2048;

    private readonly Func<string> _accent = accent ?? (() => Couch.Core.Design.DesignTokens.Colors.Accent.Hex);

    public RemoteResponse Handle(RemoteRequest r)
    {
        if (!RemoteNetwork.IsOwnHost(r.Host, port, ownAddresses()))
            return Text(421, "This address is not the Maru PC.");
        string path = r.Path.Split('?')[0];
        bool post = r.Method == "POST";
        if (post && !SameSite(r)) return Json(403, false, "Refused.");
        var phone = phones.Find(TokenFrom(r.Cookie));
        switch (r.Method, path)
        {
            case ("GET", "/"):
                return new RemoteResponse(200, "text/html; charset=utf-8", phone is null ? RemotePage.Pairing(_accent()) : RemotePage.Remote(_accent()));
            case ("POST", "/api/pair"):
                return Pair(r);
            case ("POST", "/api/press"):
                if (phone is null) return Unpaired();
                return Press(Field(r.Body, "button"));
            case ("POST", "/api/text"):
                if (phone is null) return Unpaired();
                return TypeText(Field(r.Body, "text"));
            case ("GET", "/api/state"):
                if (phone is null) return Unpaired();
                return Json(200, true, "", target.ShellConnected, target.VolumeOnTv);
            default:
                return Text(404, "Not here.");
        }
    }

    private RemoteResponse Pair(RemoteRequest r)
    {
        string name = PairedPhones.NameFrom(r.UserAgent);
        PairingResult result;
        try { result = pairing.TryPair(Field(r.Body, "code"), r.ClientAddress, name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"remote: a phone with the right code could not be saved ({ex.Message}); it was told to try again");
            return Json(503, false, "The PC could not save this phone just now. Try again in a moment.");
        }
        if (!result.Paired)
        {
            log.Line($"remote: pairing refused from {r.ClientAddress}: {Why(result.Refusal)}");
            int status = result.Refusal == PairingRefusal.TooManyTries ? 429 : 403;
            return Json(status, false, Say(result.Refusal));
        }
        log.Line($"remote: paired a phone ({result.Phone!.Name}, id {result.Phone.Id}) from {r.ClientAddress}; {phones.All.Count} paired now");
        target.Paired(result.Phone);
        return Json(200, true, "Paired. Opening the remote…", target.ShellConnected) with
        {
            SetCookie = $"{CookieName}={result.Token}; Path=/; Max-Age={(long)CookieLifetime.TotalSeconds}; HttpOnly; SameSite=Strict",
        };
    }

    private RemoteResponse Press(string? name)
    {
        if (RemoteButtons.Parse(name) is not { } button) return Json(400, false, "That button is not on this remote.");
        // The TV's volume only when it applies, as the quick menu offers it (the shell checks again).
        if (button is RemoteButton.VolumeUp or RemoteButton.VolumeDown or RemoteButton.Mute && !target.VolumeOnTv)
            return Json(200, false, "The TV's volume is not used now.", target.ShellConnected, false);
        var sent = target.Press(button);
        return Json(200, sent == RemoteDelivery.Sent, sent == RemoteDelivery.Sent ? "" : RemotePage.NotOnTv, target.ShellConnected, target.VolumeOnTv);
    }

    private RemoteResponse TypeText(string? raw)
    {
        string text = RemoteButtons.CleanText(raw);
        if (text.Length == 0) return Json(400, false, "Nothing to type.");
        var sent = target.Type(text);
        return Json(200, sent == RemoteDelivery.Sent, sent == RemoteDelivery.Sent ? "" : RemotePage.NotOnTv, target.ShellConnected);
    }

    /// <summary>A POST from the remote's own page: the custom header (a cross-site form cannot set it) and, when sent, an Origin naming this host.</summary>
    private static bool SameSite(RemoteRequest r)
    {
        if (r.RemoteHeader != "1") return false;
        return r.Origin is null || string.Equals(r.Origin, "http://" + r.Host, StringComparison.OrdinalIgnoreCase);
    }

    private static RemoteResponse Unpaired() => Json(401, false, "This phone is not paired. Open the page again to pair it.");

    /// <summary>The token from a Cookie header ("a=1; maru_remote=TOKEN"), or null.</summary>
    public static string? TokenFrom(string? cookie)
    {
        if (string.IsNullOrEmpty(cookie)) return null;
        foreach (var part in cookie.Split(';'))
        {
            int eq = part.IndexOf('=');
            if (eq > 0 && part[..eq].Trim() == CookieName) return part[(eq + 1)..].Trim();
        }
        return null;
    }

    /// <summary>One string field of a small JSON body; null when it is missing or the body is not JSON.</summary>
    public static string? Field(string body, string name)
    {
        if (body.Length is 0 or > MaxBody) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string Say(PairingRefusal r) => r switch
    {
        PairingRefusal.Wrong => "That code isn't right. Check the TV and try again.",
        PairingRefusal.Expired => "That code has run out. Choose Pair a phone on the TV for a new one.",
        PairingRefusal.TooManyTries => "Too many tries. Wait five minutes, then try again.",
        _ => "There is no code on the TV. Choose Pair a phone in Settings first.",
    };

    private static string Why(PairingRefusal r) => r switch
    {
        PairingRefusal.Wrong => "wrong code",
        PairingRefusal.Expired => "the code had run out",
        PairingRefusal.TooManyTries => $"too many tries from this address (at most {RemotePairing.MaxTriesPerAddress} in {RemotePairing.TryWindow.TotalMinutes:0} min)",
        _ => "no code on the TV",
    };

    private static RemoteResponse Text(int status, string text) => new(status, "text/plain; charset=utf-8", text);

    private static RemoteResponse Json(int status, bool ok, string message, bool? shell = null, bool? volume = null)
    {
        // Written by hand (no reflection); plain apostrophes in the messages: JSON read by the page's script, never put into HTML unescaped (nosniff).
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", ok);
            w.WriteString("message", message);
            if (shell is { } sh) w.WriteBoolean("shell", sh); else w.WriteNull("shell");
            w.WriteBoolean("volume", volume == true);
            w.WriteEndObject();
        }
        return new(status, "application/json; charset=utf-8", System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
    }
}

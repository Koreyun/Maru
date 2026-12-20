using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Couch.Core.Logging;
using Couch.Core.Secrets;
using Serilog;

namespace Couch.Media.Spotify;

/// <summary>
/// The developer client ID Maru asks Spotify with. The person's own, saved on this PC, wins; else
/// the one a private build was stamped with (tools/tv-home/spotify.local.json, git-ignored; the
/// release copy never has one, as Spotify lets only a handful of people use each).
/// </summary>
public static class SpotifyClientId
{
    public static string BuiltIn { get; } = typeof(SpotifyClientId).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "SpotifyBuiltInClientId")?.Value ?? "";

    public static string? Resolve(IApiKeys keys, string? builtIn = null) =>
        keys.Get(ApiKeyNames.SpotifyClientId) is { Length: > 0 } own ? own : (builtIn ?? BuiltIn) is { Length: > 0 } b ? b : null;

    /// <summary>32 letters and digits, as Spotify's dashboard shows it.</summary>
    public static bool LooksRight(string? text) => text?.Trim() is { Length: 32 } t && t.All(char.IsAsciiLetterOrDigit);
}

/// <summary>
/// One sign-in in the browser (the authorization code flow with PKCE): the address to open, and
/// the check that the answer belongs to it.
/// </summary>
public sealed class SpotifySignIn
{
    /// <summary>What Maru asks for: to see and control the playback, and to read playlists, recent and liked songs.</summary>
    public const string Scopes = "user-read-playback-state user-modify-playback-state user-read-currently-playing playlist-read-private playlist-read-collaborative user-read-recently-played user-library-read";

    public const int Port = 8888;
    public const string CallbackPath = "/callback";

    /// <summary>The redirect URI to add to the app in Spotify's dashboard.</summary>
    public const string RegisteredRedirect = "http://127.0.0.1:8888/callback";

    public SpotifySignIn(string clientId, int port = Port)
    {
        ClientId = clientId;
        Verifier = Url64(RandomNumberGenerator.GetBytes(64));
        State = Url64(RandomNumberGenerator.GetBytes(16));
        Redirect = $"http://127.0.0.1:{port}{CallbackPath}";
        Address = "https://accounts.spotify.com/authorize?response_type=code&code_challenge_method=S256"
            + "&client_id=" + Uri.EscapeDataString(clientId)
            + "&scope=" + Uri.EscapeDataString(Scopes)
            + "&redirect_uri=" + Uri.EscapeDataString(Redirect)
            + "&state=" + State
            + "&code_challenge=" + Url64(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));
    }

    public string ClientId { get; }
    public string Verifier { get; }
    public string State { get; }
    public string Redirect { get; }

    /// <summary>Spotify's page to open in the browser.</summary>
    public string Address { get; }

    /// <summary>
    /// What a request to the callback means: the code; that the person said no (Denied); or
    /// neither, for a request that is not this sign-in's answer (a wrong state, the browser's favicon).
    /// </summary>
    public (string? Code, bool Denied) Read(string pathAndQuery)
    {
        int q = pathAndQuery.IndexOf('?');
        if (q < 0 || pathAndQuery[..q] != CallbackPath) return (null, false);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in pathAndQuery[(q + 1)..].Split('&'))
            if (pair.Split('=', 2) is [var k, var v]) values[k] = Uri.UnescapeDataString(v.Replace('+', ' '));
        if (!values.TryGetValue("state", out var state) || state != State) return (null, false);
        return values.TryGetValue("code", out var code) && code.Length > 0 ? (code, false) : (null, values.ContainsKey("error"));
    }

    private static string Url64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// Waits on this PC for Spotify's page to send the browser back: a one-answer web server on the
/// loopback address only, up while a sign-in runs and no longer. A plain TcpListener, which needs
/// no administrator's reservation.
/// </summary>
public sealed class SpotifyCallback : IDisposable
{
    private readonly TcpListener _listener;
    private readonly ILogger _log;

    /// <summary>On the registered port, else any free one (with PKCE Spotify takes any port of the loopback address).</summary>
    public SpotifyCallback(ILogger log, int port = SpotifySignIn.Port)
    {
        _log = log;
        _listener = new TcpListener(IPAddress.Loopback, port);
        try { _listener.Start(); }
        catch (SocketException ex)
        {
            log.Line($"spotify: port {port} is in use ({ex.SocketErrorCode}); using a free one");
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
        }
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public int Port { get; }

    /// <summary>The code from the browser; null when the person said no.</summary>
    public async Task<string?> WaitAsync(SpotifySignIn signIn, CancellationToken ct)
    {
        while (true)
        {
            using var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                string? line = await reader.ReadLineAsync(limit.Token).ConfigureAwait(false);
                string path = line?.Split(' ') is ["GET", var p, ..] ? p : "";
                while (await reader.ReadLineAsync(limit.Token).ConfigureAwait(false) is { Length: > 0 }) { }
                var (code, denied) = signIn.Read(path);
                string? words = code is not null ? "Signed in. You can close this tab and go back to Maru."
                    : denied ? "Not signed in. You can close this tab and try again from Maru." : null;
                // The code counts even when the browser went away before its page was written.
                try { await AnswerAsync(stream, words, limit.Token).ConfigureAwait(false); }
                catch (IOException) when (code is not null) { }
                if (code is not null) return code;
                if (denied) { _log.Line("spotify: the sign-in was turned down on Spotify's page"); return null; }
            }
            catch (Exception ex) when (ex is IOException or SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                _log.Debug("{Line:l}", $"spotify: a request to the sign-in page ended early ({ex.GetType().Name})");
            }
        }
    }

    private static async Task AnswerAsync(NetworkStream stream, string? words, CancellationToken ct)
    {
        string body = words is null ? "" : "<!doctype html><meta charset=utf-8><title>Maru</title>"
            + "<body style=\"font:20px 'Segoe UI',sans-serif;background:#15110d;color:#f2e9dc;display:grid;place-items:center;height:90vh\"><p>" + words + "</p>";
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        string head = $"HTTP/1.1 {(words is null ? "404 Not Found" : "200 OK")}\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n"
            + $"Referrer-Policy: no-referrer\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => _listener.Stop();
}

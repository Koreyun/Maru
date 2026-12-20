using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Couch.Tv.WebOs;

/// <summary>One open connection to the TV's SSAP WebSocket: whole text messages in and out.</summary>
public interface IWebOsSocket : IAsyncDisposable
{
    Task SendAsync(string text, CancellationToken ct);

    /// <summary>The next whole text message from the TV. Throws when the connection ends.</summary>
    Task<string> ReceiveAsync(CancellationToken ct);
}

/// <summary>The network, as the LG driver sees it. Faked in tests: no test touches a TV.</summary>
public interface IWebOsNetwork
{
    /// <summary>Opens wss://&lt;address&gt;:3001. Throws if the TV does not answer before ct ends.</summary>
    Task<IWebOsSocket> ConnectAsync(string address, CancellationToken ct);

    /// <summary>Sends a Wake-on-LAN magic packet for this TV (broadcast). Returns a line for the log.</summary>
    string WakeOnLan(byte[] packet, string address);
}

/// <summary>The real network: ClientWebSocket and a UDP broadcast. No package needed.</summary>
public sealed class WebOsNetwork : IWebOsNetwork
{
    public const int SecurePort = 3001;

    public async Task<IWebOsSocket> ConnectAsync(string address, CancellationToken ct)
    {
        var ws = new ClientWebSocket();
        // The TV's certificate is self-signed. Only the one address from lg-tv.json is ever dialled.
        ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        ws.Options.KeepAliveInterval = TimeSpan.Zero;
        try
        {
            await ws.ConnectAsync(new Uri($"wss://{Host(address)}:{SecurePort}"), ct).ConfigureAwait(false);
            return new Socket(ws);
        }
        catch
        {
            ws.Dispose();
            throw;
        }
    }

    /// <summary>To 255.255.255.255 and to the TV's /24 broadcast (as tools\lg-tv does), UDP port 9.</summary>
    public string WakeOnLan(byte[] packet, string address)
    {
        var targets = new List<IPEndPoint> { new(IPAddress.Broadcast, 9) };
        if (IPAddress.TryParse(Host(address), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            b[3] = 255;
            targets.Add(new IPEndPoint(new IPAddress(b), 9));
        }
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        var sent = new List<string>();
        foreach (var t in targets)
        {
            try { udp.Send(packet, packet.Length, t); sent.Add(t.ToString()); }
            catch (SocketException ex) { sent.Add($"{t} failed ({ex.SocketErrorCode})"); }
        }
        return "Wake-on-LAN to " + string.Join(", ", sent);
    }

    private static string Host(string address) => address.Split(':')[0].Trim();

    private sealed class Socket(ClientWebSocket ws) : IWebOsSocket
    {
        public Task SendAsync(string text, CancellationToken ct) =>
            ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, ct);

        public async Task<string> ReceiveAsync(CancellationToken ct)
        {
            var buffer = new byte[16 * 1024];
            using var whole = new MemoryStream();
            while (true)
            {
                var r = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close) throw new WebSocketException("the TV closed the connection");
                whole.Write(buffer, 0, r.Count);
                if (r.EndOfMessage) return Encoding.UTF8.GetString(whole.ToArray());
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", cts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception) { /* closing politely is a courtesy only */ }
            ws.Dispose();
        }
    }
}

/// <summary>
/// A registered conversation with the TV over one socket: requests go out with their own ids,
/// and the reply with the same id is the answer (the TV may send other messages in between).
/// </summary>
public sealed class WebOsSession(IWebOsSocket socket, TimeSpan timeout) : IAsyncDisposable
{
    private int _next;

    /// <summary>Registers with the saved key. False if the TV did not accept it (it refuses, or shows a
    /// pairing prompt). Throws WebOsException when it says nothing at all, which is no refusal.</summary>
    public async Task<bool> RegisterAsync(string clientKey)
    {
        using var cts = new CancellationTokenSource(timeout);
        bool prompted = false;
        try
        {
            await socket.SendAsync(WebOsProtocol.Register(clientKey), cts.Token).ConfigureAwait(false);
            while (true)
            {
                var m = WebOsProtocol.Parse(await socket.ReceiveAsync(cts.Token).ConfigureAwait(false));
                if (m is null || m.Id != "register_0") continue;
                if (m.Type == "registered") return true;
                if (m.Type == "error") return false;
                prompted = true; // "response" with a pairingType: the TV is asking someone to accept; wait for "registered"
            }
        }
        catch (OperationCanceledException)
        {
            if (prompted) return false;
            throw new WebOsException($"register: no answer in {timeout.TotalSeconds:0.#} s");
        }
    }

    /// <summary>
    /// Pairing: registers without a key, so the TV shows its Accept prompt, and waits up to
    /// <paramref name="wait"/> for the person to answer it. Returns the new key, or null and why.
    /// <paramref name="prompted"/> runs when the TV says the prompt is up.
    /// </summary>
    public async Task<(string? Key, string Problem)> PairAsync(TimeSpan wait, Action? prompted = null)
    {
        using var cts = new CancellationTokenSource(wait);
        try
        {
            await socket.SendAsync(WebOsProtocol.Register(null), cts.Token).ConfigureAwait(false);
            while (true)
            {
                var m = WebOsProtocol.Parse(await socket.ReceiveAsync(cts.Token).ConfigureAwait(false));
                if (m is null || m.Id != "register_0") continue;
                if (m.Type == "registered")
                {
                    string? key = WebOsProtocol.Text(m.Payload, "client-key");
                    return key is { Length: > 0 } ? (key, "") : (null, "the TV accepted but sent no pairing key");
                }
                if (m.Type == "error") return (null, "the TV refused (" + (m.Error ?? "no reason given") + ")");
                if (WebOsProtocol.Text(m.Payload, "pairingType") is not null) prompted?.Invoke();
            }
        }
        catch (OperationCanceledException) { return (null, $"nobody chose Accept on the TV within {wait.TotalSeconds:0} s"); }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or IOException) { return (null, "the TV closed the connection (" + ex.Message + ")"); }
    }

    /// <summary>One request and its answer's payload. Throws WebOsException on an error reply or a timeout.</summary>
    public async Task<System.Text.Json.JsonElement> RequestAsync(string uri, JsonObject? payload = null)
    {
        string id = "maru_" + Interlocked.Increment(ref _next).ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await socket.SendAsync(WebOsProtocol.Request(id, uri, payload), cts.Token).ConfigureAwait(false);
            while (true)
            {
                var m = WebOsProtocol.Parse(await socket.ReceiveAsync(cts.Token).ConfigureAwait(false));
                if (m is null || m.Id != id) continue;
                if (m.Type == "error") throw new WebOsException($"{uri}: {m.Error ?? "error"}");
                return m.Payload;
            }
        }
        catch (OperationCanceledException)
        {
            // A receive given up on ends a ClientWebSocket: nothing more can be sent on this one.
            Broken = true;
            throw new WebOsException($"{uri}: no answer in {timeout.TotalSeconds:0.#} s");
        }
    }

    /// <summary>A request timed out, which ended the connection: a new session is needed for the next.</summary>
    public bool Broken { get; private set; }

    public ValueTask DisposeAsync() => socket.DisposeAsync();
}

public sealed class WebOsException(string message) : Exception(message);

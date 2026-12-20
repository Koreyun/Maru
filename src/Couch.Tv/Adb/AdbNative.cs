using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Tv.Adb;

/// <summary>Opens the byte stream to a TV. TCP in the app; a fake device in tests.</summary>
public interface IAdbConnector
{
    Task<Stream> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct);
}

/// <summary>A plain TCP socket with a connect timeout; Nagle off so small messages go out at once.</summary>
public sealed class TcpAdbConnector : IAdbConnector
{
    public async Task<Stream> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            socket.Dispose();
            throw new TimeoutException();
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>How long the built-in client waits for each step.</summary>
public sealed record AdbNativeTimeouts
{
    public TimeSpan Connect { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan Reply { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>A background send waits this long for someone to choose Allow on the TV.</summary>
    public TimeSpan BackgroundAuthWait { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>The wake command sleeps up to 9 s on the TV, so allow it plenty.</summary>
    public TimeSpan BackgroundShell { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Couch's own adb client (TvAdbClient = builtin): no adb.exe, no adb server. Each command
/// opens its own connection, signs in with the key from AdbKeyStore, runs "shell:", and closes.
/// Every attempt is logged: what was sent, how the TV answered, how long it took.
/// </summary>
public sealed class AdbNative(AdbKeyStore keys, IAdbConnector connector, ILogger log, AdbNativeTimeouts? timeouts = null) : IAdbTransport
{
    public const int DefaultPort = 5555;

    private readonly AdbNativeTimeouts _t = timeouts ?? new AdbNativeTimeouts();
    private readonly object _queueGate = new();
    private Task _queue = Task.CompletedTask;

    public string Name => AdbTransports.Builtin;
    public bool IsAvailable => true;
    public string Location => $"built-in client, key {keys.PrivateKeyPath}{(keys.ReadOnly ? " (Android SDK key, read only)" : "")}";

    /// <summary>The background queue; tests wait on it.</summary>
    public Task Pending { get { lock (_queueGate) return _queue; } }

    public bool WaitIdle(TimeSpan limit) => Task.WaitAny([Pending], limit) == 0;

    public AdbConnectResult Connect(string address, TimeSpan authWait) =>
        Run(address, authWait, conn => Task.FromResult<AdbShellResult?>(null)).GetAwaiter().GetResult().Connect;

    public AdbShellResult Shell(string address, string command, TimeSpan timeout)
    {
        var (c, shell) = Run(address, _t.BackgroundAuthWait, conn => ShellOrNull(conn, command, timeout)).GetAwaiter().GetResult();
        return shell ?? new AdbShellResult(false, "", c.Detail);
    }

    public void ShellInBackground(string address, string command)
    {
        lock (_queueGate)
        {
            _queue = _queue.ContinueWith(_ => Send(address, command), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Beside the queue, on its own connection: a volume press must not wait for the nine seconds of a wake.</summary>
    public void ShellNow(string address, string command) => _ = Task.Run(() => Send(address, command));

    private void Send(string address, string command)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            log.Line($"tv: builtin adb: sending to {address}: {command}");
            var (c, shell) = Run(address, _t.BackgroundAuthWait, conn => ShellOrNull(conn, command, _t.BackgroundShell)).GetAwaiter().GetResult();
            string took = sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms";
            if (shell is null)
            {
                string hint = c.State == AdbConnectState.Unauthorized ? " - allow this PC on the TV, or run maru-agent tv setup --live" : "";
                log.Warn($"tv: builtin adb: not sent ({c.State}: {c.Detail}){hint}; {took}");
            }
            else if (shell.Ok) log.Line($"tv: builtin adb: done in {took}{Printed(shell.Output)}");
            else log.Warn($"tv: builtin adb: {shell.Error} after {took}{Printed(shell.Output)}");
        }
        catch (Exception ex) { log.Warn($"tv: builtin adb: could not send to {address}: {ex.Message}"); }
    }

    private static async Task<AdbShellResult?> ShellOrNull(AdbConnection conn, string command, TimeSpan timeout) =>
        await conn.ShellAsync(command, timeout).ConfigureAwait(false);

    /// <summary>Connects, signs in, runs the step if signed in, and always closes the connection.</summary>
    private async Task<(AdbConnectResult Connect, AdbShellResult? Shell)> Run(string address, TimeSpan authWait, Func<AdbConnection, Task<AdbShellResult?>> step)
    {
        if (!TryParse(address, out string host, out int port))
            return (new(AdbConnectState.Failed, $"'{address}' is not a TV address (host or host:port)"), null);

        Stream stream;
        try { stream = await connector.ConnectAsync(host, port, _t.Connect, CancellationToken.None).ConfigureAwait(false); }
        catch (TimeoutException) { return (new(AdbConnectState.Unreachable, $"no answer from {host}:{port} within {_t.Connect.TotalSeconds:0.#} s"), null); }
        catch (SocketException ex) { return (new(AdbConnectState.Unreachable, $"{host}:{port}: {ex.Message}"), null); }

        using var conn = new AdbConnection(stream);
        try
        {
            var key = keys.Key();
            var c = await conn.HandshakeAsync(key, keys.PublicKeyText(), _t.Reply, authWait).ConfigureAwait(false);
            if (!c.Connected) return (c, null);
            return (c, await step(conn).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or AdbProtocolException or SocketException or System.Security.Cryptography.CryptographicException)
        {
            return (new(AdbConnectState.Failed, ex.Message), null);
        }
    }

    /// <summary>"10.0.0.6" or "10.0.0.6:5555"; the port defaults to adb's 5555.</summary>
    public static bool TryParse(string address, out string host, out int port)
    {
        host = address.Trim();
        port = DefaultPort;
        int colon = host.LastIndexOf(':');
        if (colon > 0 && host.IndexOf(':') == colon)
        {
            if (!int.TryParse(host[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535) return false;
            host = host[..colon];
        }
        return host.Length > 0;
    }

    private static string Printed(string output)
    {
        string o = output.Trim().ReplaceLineEndings(" | ");
        if (o.Length == 0) return "";
        return "; printed: " + (o.Length > 300 ? o[..300] + "..." : o);
    }
}

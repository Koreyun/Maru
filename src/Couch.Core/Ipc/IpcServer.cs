using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Ipc;

/// <summary>
/// The agent's side of the pipe. Accepts shells, does the handshake (Hello, then Welcome or
/// Reject), answers Ping and StatusRequest itself and hands every other message to
/// MessageReceived. One shell is current at a time: a newer one replaces the older link.
/// MessageReceived is raised on a background thread; handlers must not block for long.
/// </summary>
public sealed class IpcServer : IAsyncDisposable
{
    /// <summary>How long a new connection has to say Hello.</summary>
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);

    private readonly IIpcListener _listener;
    private readonly ILogger _log;
    private readonly Func<Status> _status;
    private readonly string _agentVersion;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private IpcChannel? _current;
    private Task? _accepting;

    public IpcServer(IIpcListener listener, ILogger log, Func<Status> status, string agentVersion)
    {
        _listener = listener;
        _log = log;
        _status = status;
        _agentVersion = agentVersion;
    }

    public event Action<IpcMessage>? MessageReceived;
    public event Action? ShellConnected;
    public event Action? ShellDisconnected;

    public bool IsConnected { get { lock (_gate) return _current is not null; } }

    public void Start()
    {
        _accepting ??= Task.Run(AcceptLoop);
        _log.Line("ipc: listening on " + _listener.Address);
    }

    /// <summary>Sends to the current shell. False when no shell is connected or the send failed.</summary>
    public async Task<bool> SendAsync(IpcMessage message, CancellationToken ct = default)
    {
        IpcChannel? channel;
        lock (_gate) channel = _current;
        if (channel is null) return false;
        try
        {
            await channel.SendAsync(message, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or IpcProtocolException)
        {
            _log.Line($"ipc: could not send {message.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            Stream stream;
            try { stream = await _listener.AcceptAsync(_stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (Exception ex)
            {
                _log.Warn("ipc: accept failed: " + ex.Message);
                try { await Task.Delay(1000, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                continue;
            }
            _ = Task.Run(() => Serve(new IpcChannel(stream)));
        }
    }

    private async Task Serve(IpcChannel channel)
    {
        var ct = _stop.Token;
        try
        {
            var first = await channel.ReceiveAsync(HandshakeTimeout, ct).ConfigureAwait(false);
            if (first is not Hello hello)
            {
                _log.Line($"ipc: a connection started with {first?.GetType().Name ?? "nothing"} instead of Hello; closed");
                await channel.DisposeAsync().ConfigureAwait(false);
                return;
            }
            if (hello.Version != IpcProtocol.Version)
            {
                string reason = $"protocol version {hello.Version} is not supported; the agent speaks {IpcProtocol.Version}";
                _log.Line($"ipc: refused {hello.App} (pid {hello.ProcessId}): {reason}");
                await channel.SendAsync(new Reject(reason), ct).ConfigureAwait(false);
                await channel.DisposeAsync().ConfigureAwait(false);
                return;
            }
            await channel.SendAsync(new Welcome(IpcProtocol.Version, _agentVersion), ct).ConfigureAwait(false);
            await channel.SendAsync(_status(), ct).ConfigureAwait(false);
            if (hello.Query)
            {
                // Only asking: answered above. The shell's link (if any) stays the current one.
                _log.Line($"ipc: {hello.App} (pid {hello.ProcessId}) asked for the status; answered, link closed");
                await channel.DisposeAsync().ConfigureAwait(false);
                return;
            }

            IpcChannel? previous;
            lock (_gate) { previous = _current; _current = channel; }
            if (previous is not null)
            {
                _log.Line("ipc: a newer shell connected; dropping the older link");
                await previous.DisposeAsync().ConfigureAwait(false);
            }
            _log.Line($"ipc: {hello.App} connected (pid {hello.ProcessId}, protocol {hello.Version})");
            Raise(ShellConnected, "a shell connecting");

            while (!ct.IsCancellationRequested)
            {
                var message = await channel.ReceiveAsync(ct).ConfigureAwait(false);
                if (message is null) break;
                switch (message)
                {
                    case Ping ping: await channel.SendAsync(new Pong(ping.Id), ct).ConfigureAwait(false); break;
                    case Pong: break;
                    case StatusRequest: await channel.SendAsync(_status(), ct).ConfigureAwait(false); break;
                    case UnknownMessage u: _log.Line($"ipc: ignored a message this agent does not know: {u.Type}"); break;
                    default:
                        _log.Line("ipc: shell says " + Describe(message));
                        try { MessageReceived?.Invoke(message); }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Warn($"ipc: handling {message.GetType().Name} failed: {ex}"); }
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { _log.Line("ipc: a connection did not say Hello in time; closed"); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or IpcProtocolException)
        {
            _log.Line("ipc: link ended: " + ex.Message);
        }
        catch (Exception ex) { _log.Warn("ipc: link failed: " + ex); }
        finally
        {
            bool wasCurrent;
            lock (_gate)
            {
                wasCurrent = ReferenceEquals(_current, channel);
                if (wasCurrent) _current = null;
            }
            await channel.DisposeAsync().ConfigureAwait(false);
            if (wasCurrent)
            {
                _log.Line("ipc: shell disconnected");
                Raise(ShellDisconnected, "the shell going");
            }
        }
    }

    /// <summary>
    /// Each handler on its own: one that fails is logged and the rest still run (the shell going
    /// tells both the shell's requests and the music pause). Thrown on, a failure in ShellConnected
    /// dropped the link it had just made, so the shell reconnected every 2 s for good.
    /// </summary>
    private void Raise(Action? handlers, string what)
    {
        if (handlers is null) return;
        foreach (var h in handlers.GetInvocationList().Cast<Action>())
        {
            try { h(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Warn($"ipc: a handler of {what} failed: {ex}"); }
        }
    }

    internal static string Describe(IpcMessage m) => m switch
    {
        GameStarted g => $"GameStarted {g.GameId}",
        GameEnded g => $"GameEnded {g.GameId}",
        PlayerChanged p => $"PlayerChanged {(p.Open ? "open" : "closed")}",
        CoverForGame c => $"CoverForGame {c.GameId}",
        ReleaseGameCover r => $"ReleaseGameCover {r.GameId}",
        _ => m.GetType().Name,
    };

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        IpcChannel? channel;
        lock (_gate) { channel = _current; _current = null; }
        if (channel is not null) await channel.DisposeAsync().ConfigureAwait(false);
        await _listener.DisposeAsync().ConfigureAwait(false);
        if (_accepting is not null) { try { await _accepting.ConfigureAwait(false); } catch { } }
    }
}

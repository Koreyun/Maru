using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Ipc;

/// <summary>Timings for the shell's side of the pipe. Defaults are for real use; tests shorten them.</summary>
public sealed record IpcClientOptions
{
    /// <summary>How long one attempt to open the pipe may take.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long the agent has to answer Hello.</summary>
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Wait between attempts while the agent is not there.</summary>
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Wait before trying again after the agent refused us (a version mismatch will not fix itself quickly).</summary>
    public TimeSpan RejectedDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>A Ping this often while connected.</summary>
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The link counts as dead when nothing at all arrived for this long.</summary>
    public TimeSpan DeadAfter { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>
/// The shell's side of the pipe: connects, says Hello, keeps the link alive with Ping, and
/// reconnects whenever the agent goes away (the agent may start after the shell, or restart).
/// MessageReceived and ConnectionChanged are raised on a background thread.
/// </summary>
public sealed class IpcClient : IAsyncDisposable
{
    private readonly IIpcConnector _connector;
    private readonly string _app;
    private readonly ILogger _log;
    private readonly IpcClientOptions _o;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private IpcChannel? _current;
    private Task? _loop;
    private long _pingId;
    private TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IpcClient(IIpcConnector connector, string app, ILogger log, IpcClientOptions? options = null)
    {
        _connector = connector;
        _app = app;
        _log = log;
        _o = options ?? new IpcClientOptions();
    }

    public event Action<IpcMessage>? MessageReceived;

    /// <summary>True when connected, false when the link was lost.</summary>
    public event Action<bool>? ConnectionChanged;

    public bool IsConnected { get { lock (_gate) return _current is not null; } }

    /// <summary>The agent's last Status, if any.</summary>
    public Status? LastStatus { get; private set; }

    public void Start() => _loop ??= Task.Run(Loop);

    /// <summary>Waits until connected (true) or the timeout passes (false).</summary>
    public async Task<bool> WaitConnectedAsync(TimeSpan timeout)
    {
        Task wait;
        lock (_gate) { if (_current is not null) return true; wait = _connected.Task; }
        return await Task.WhenAny(wait, Task.Delay(timeout)).ConfigureAwait(false) == wait;
    }

    /// <summary>Sends to the agent. False when not connected or the send failed (the caller logs what it meant to do).</summary>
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

    private async Task Loop()
    {
        var ct = _stop.Token;
        bool reportedWaiting = false;
        while (!ct.IsCancellationRequested)
        {
            TimeSpan delay = _o.ReconnectDelay;
            IpcChannel? channel = null;
            try
            {
                var stream = await _connector.ConnectAsync(_o.ConnectTimeout, ct).ConfigureAwait(false);
                channel = new IpcChannel(stream);
                await channel.SendAsync(new Hello(IpcProtocol.Version, _app, Environment.ProcessId), ct).ConfigureAwait(false);
                var answer = await channel.ReceiveAsync(_o.HandshakeTimeout, ct).ConfigureAwait(false);
                switch (answer)
                {
                    case Welcome w:
                        reportedWaiting = false;
                        _log.Line($"ipc: connected to the agent {w.AgentVersion} at {_connector.Address} (protocol {w.Version})");
                        await RunConnected(channel, ct).ConfigureAwait(false);
                        break;
                    case Reject r:
                        _log.Warn("ipc: the agent refused the link: " + r.Reason);
                        delay = _o.RejectedDelay;
                        break;
                    default:
                        _log.Line($"ipc: the agent answered Hello with {answer?.GetType().Name ?? "nothing"}; trying again");
                        break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ObjectDisposedException or IpcProtocolException or OperationCanceledException)
            {
                // The agent is not running yet, or went away. Say so once, not every 2 seconds.
                if (!reportedWaiting) _log.Line($"ipc: no agent at {_connector.Address} ({ex.Message}); retrying every {_o.ReconnectDelay.TotalSeconds:0.#} s");
                reportedWaiting = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Anything else (a handler, a surprise in the stream): this link is over, the loop
                // is not. Thrown on, it ended the loop and the shell never heard the agent again.
                _log.Warn("ipc: the link to the agent failed; trying again: " + ex);
            }
            finally
            {
                if (channel is not null) await channel.DisposeAsync().ConfigureAwait(false);
            }
            try { await Task.Delay(delay, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    private async Task RunConnected(IpcChannel channel, CancellationToken ct)
    {
        long lastHeard = Environment.TickCount64;
        lock (_gate) { _current = channel; _connected.TrySetResult(); }
        Raise(true);
        using var linkDown = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var keepAlive = Task.Run(async () =>
        {
            try
            {
                while (!linkDown.IsCancellationRequested)
                {
                    await Task.Delay(_o.PingInterval, linkDown.Token).ConfigureAwait(false);
                    if (Environment.TickCount64 - Interlocked.Read(ref lastHeard) > (long)_o.DeadAfter.TotalMilliseconds)
                    {
                        _log.Line($"ipc: nothing from the agent for {_o.DeadAfter.TotalSeconds:0.#} s; reconnecting");
                        await channel.DisposeAsync().ConfigureAwait(false); // ends the read below
                        return;
                    }
                    await channel.SendAsync(new Ping(Interlocked.Increment(ref _pingId)), linkDown.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        });
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var message = await channel.ReceiveAsync(ct).ConfigureAwait(false);
                if (message is null) { _log.Line("ipc: the agent closed the link"); break; }
                Interlocked.Exchange(ref lastHeard, Environment.TickCount64);
                switch (message)
                {
                    case Ping ping: await channel.SendAsync(new Pong(ping.Id), ct).ConfigureAwait(false); break;
                    case Pong: break;
                    case UnknownMessage u: _log.Line($"ipc: ignored a message this shell does not know: {u.Type}"); break;
                    default:
                        if (message is Status st) LastStatus = st;
                        _log.Line("ipc: agent says " + IpcServer.Describe(message));
                        // A handler that fails costs that one message, not the link.
                        try { MessageReceived?.Invoke(message); }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Warn($"ipc: handling {message.GetType().Name} failed: {ex}"); }
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or IpcProtocolException)
        {
            if (!ct.IsCancellationRequested) _log.Line("ipc: link to the agent ended: " + ex.Message);
        }
        finally
        {
            linkDown.Cancel();
            try { await keepAlive.ConfigureAwait(false); } catch { }
            lock (_gate)
            {
                _current = null;
                _connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            Raise(false);
        }
    }

    private void Raise(bool up)
    {
        try { ConnectionChanged?.Invoke(up); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Warn($"ipc: a handler of the link going {(up ? "up" : "down")} failed: {ex}"); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        IpcChannel? channel;
        lock (_gate) channel = _current;
        if (channel is not null) await channel.DisposeAsync().ConfigureAwait(false);
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch { } }
    }
}

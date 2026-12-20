namespace Couch.Core.Ipc;

/// <summary>
/// The agent's end: hands out one stream per shell that connects. The named-pipe version
/// lives in Platform.Windows; tests use an in-memory one.
/// </summary>
public interface IIpcListener : IAsyncDisposable
{
    /// <summary>Waits for the next shell to connect.</summary>
    Task<Stream> AcceptAsync(CancellationToken ct);

    /// <summary>For the log: where it listens.</summary>
    string Address { get; }
}

/// <summary>The shell's end: opens a stream to the agent, or throws (TimeoutException, IOException).</summary>
public interface IIpcConnector
{
    Task<Stream> ConnectAsync(TimeSpan timeout, CancellationToken ct);

    string Address { get; }
}

/// <summary>
/// One connection: sends and receives whole messages over a stream. Sends from several threads
/// are serialised; there is a single reader (the receive loop).
/// </summary>
public sealed class IpcChannel(Stream stream) : IAsyncDisposable
{
    private readonly SemaphoreSlim _write = new(1, 1);
    private int _disposed;

    public async Task SendAsync(IpcMessage message, CancellationToken ct = default)
    {
        var payload = IpcCodec.Encode(message);
        await _write.WaitAsync(ct).ConfigureAwait(false);
        try { await IpcCodec.WriteFrameAsync(stream, payload, ct).ConfigureAwait(false); }
        finally { _write.Release(); }
    }

    /// <summary>The next message, or null when the other side closed the connection.</summary>
    public async Task<IpcMessage?> ReceiveAsync(CancellationToken ct = default)
    {
        var frame = await IpcCodec.ReadFrameAsync(stream, ct).ConfigureAwait(false);
        return frame is null ? null : IpcCodec.Decode(frame);
    }

    /// <summary>Like ReceiveAsync, but gives up after <paramref name="timeout"/> (TimeoutException).
    /// Only for the handshake: a read cut off in the middle leaves the channel unusable.</summary>
    public async Task<IpcMessage?> ReceiveAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { return await ReceiveAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"no message within {timeout.TotalSeconds:0.#} s");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        try { await stream.DisposeAsync().ConfigureAwait(false); } catch { }
    }
}

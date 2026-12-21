using System.Threading.Channels;
using Couch.Core.Ipc;

namespace Couch.Tests.Ipc;

/// <summary>One end of an in-memory duplex pipe. Closing either end ends the other's reads (0 bytes).</summary>
public sealed class DuplexEnd : Stream
{
    private readonly Channel<byte[]> _in;
    private readonly Channel<byte[]> _out;
    private byte[]? _pending;
    private int _offset;
    private bool _closed;

    private DuplexEnd(Channel<byte[]> @in, Channel<byte[]> @out) { _in = @in; _out = @out; }

    public static (DuplexEnd A, DuplexEnd B) Pair()
    {
        var ab = Channel.CreateUnbounded<byte[]>();
        var ba = Channel.CreateUnbounded<byte[]>();
        return (new DuplexEnd(ba, ab), new DuplexEnd(ab, ba));
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_pending is null || _offset >= _pending.Length)
        {
            if (!await _in.Reader.WaitToReadAsync(ct)) return 0;
            if (!_in.Reader.TryRead(out _pending)) return 0;
            _offset = 0;
        }
        int n = Math.Min(buffer.Length, _pending.Length - _offset);
        _pending.AsMemory(_offset, n).CopyTo(buffer);
        _offset += n;
        return n;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!_out.Writer.TryWrite(buffer.ToArray())) throw new IOException("the other end is closed");
        return ValueTask.CompletedTask;
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;

    protected override void Dispose(bool disposing)
    {
        if (_closed) return;
        _closed = true;
        _out.Writer.TryComplete();
        _in.Writer.TryComplete();
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>An in-memory "pipe name": a listener the connector reaches while it is open.</summary>
public sealed class InMemoryPipe : IIpcConnector
{
    private InMemoryListener? _listener;

    public string Address => "memory";

    /// <summary>Opens a new listener on this name (an agent starting).</summary>
    public InMemoryListener Listen() => _listener = new InMemoryListener(this);

    internal void Closed(InMemoryListener l) { if (ReferenceEquals(_listener, l)) _listener = null; }

    public Task<Stream> ConnectAsync(TimeSpan timeout, CancellationToken ct)
    {
        var l = _listener ?? throw new IOException("nobody is listening");
        var (client, server) = DuplexEnd.Pair();
        l.Incoming.Writer.TryWrite(server);
        return Task.FromResult<Stream>(client);
    }
}

public sealed class InMemoryListener(InMemoryPipe pipe) : IIpcListener
{
    internal Channel<Stream> Incoming { get; } = Channel.CreateUnbounded<Stream>();

    public string Address => "memory";

    public async Task<Stream> AcceptAsync(CancellationToken ct) => await Incoming.Reader.ReadAsync(ct);

    public ValueTask DisposeAsync()
    {
        pipe.Closed(this);
        Incoming.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}

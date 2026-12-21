using System.Runtime.Versioning;
using Couch.Core.Ipc;
using Couch.Platform.Windows.Ipc;
using Serilog;

namespace Couch.Tests.Ipc;

/// <summary>
/// The agent keeps its pipe open all day while shells come and go and the update command asks
/// how it is. Every link it accepts must be closed again: connect, query and disconnect in a loop,
/// and count what is left.
/// </summary>
public class IpcLeakTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly ILogger _log = new LoggerConfiguration().CreateLogger();

    /// <summary>An in-memory listener that counts the server ends it hands out and how many were disposed.</summary>
    private sealed class CountingPipe : IIpcConnector
    {
        private readonly InMemoryPipe _inner = new();
        private CountingListener? _listener;
        public int Accepted => _listener?.Accepted ?? 0;
        public int Disposed => _listener?.Disposed ?? 0;
        public string Address => "memory";
        public IIpcListener Listen() => _listener = new CountingListener(_inner.Listen());
        public Task<Stream> ConnectAsync(TimeSpan timeout, CancellationToken ct) => _inner.ConnectAsync(timeout, ct);
    }

    private sealed class CountingListener(InMemoryListener inner) : IIpcListener
    {
        private int _accepted, _disposed;
        public int Accepted => Volatile.Read(ref _accepted);
        public int Disposed => Volatile.Read(ref _disposed);
        public string Address => inner.Address;

        public async Task<Stream> AcceptAsync(CancellationToken ct)
        {
            var s = await inner.AcceptAsync(ct);
            Interlocked.Increment(ref _accepted);
            return new Counted(s, () => Interlocked.Increment(ref _disposed));
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>Passes everything through; counts its first Dispose.</summary>
    private sealed class Counted(Stream inner, Action disposed) : Stream
    {
        private int _done;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReadAsync(buffer, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override void Flush() => inner.Flush();
        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) { inner.Dispose(); disposed(); }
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

    private static async Task Until(Func<bool> done)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!done() && DateTime.UtcNow < deadline) await Task.Delay(10);
    }

    [Fact]
    public async Task Every_link_the_agent_accepts_is_closed_after_connect_query_and_disconnect()
    {
        var pipe = new CountingPipe();
        await using var server = new IpcServer(pipe.Listen(), _log, () => new Status(false, false, "couch"), "test");
        int connected = 0, disconnected = 0;
        server.ShellConnected += () => Interlocked.Increment(ref connected);
        server.ShellDisconnected += () => Interlocked.Increment(ref disconnected);
        server.Start();

        const int Rounds = 100;
        for (int i = 0; i < Rounds; i++)
        {
            await using (var shell = new IpcClient(pipe, "test-shell", _log, new IpcClientOptions { ReconnectDelay = TimeSpan.FromMilliseconds(10) }))
            {
                shell.Start();
                Assert.True(await shell.WaitConnectedAsync(Wait));
                Assert.NotNull(await IpcQuery.StatusAsync(pipe, "test-update", _log, Wait));
                await Until(() => server.IsConnected);
                Assert.True(server.IsConnected); // the query left the shell's link alone
            }
            await Until(() => !server.IsConnected);
        }

        await Until(() => pipe.Disposed == pipe.Accepted);
        Assert.Equal(Rounds * 2, pipe.Accepted);
        Assert.Equal(pipe.Accepted, pipe.Disposed);
        Assert.False(server.IsConnected);
        Assert.Equal(Rounds, Volatile.Read(ref connected));
        await Until(() => Volatile.Read(ref disconnected) == Rounds);
        Assert.Equal(Rounds, Volatile.Read(ref disconnected));
    }

    [Fact]
    public async Task A_shell_that_never_says_hello_and_one_that_is_replaced_are_both_closed()
    {
        var pipe = new CountingPipe();
        await using var server = new IpcServer(pipe.Listen(), _log, () => new Status(false, false, "couch"), "test");
        server.Start();
        for (int i = 0; i < 20; i++)
        {
            // Connects and goes away without a word.
            var silent = await pipe.ConnectAsync(Wait, CancellationToken.None);
            await silent.DisposeAsync();
        }
        // Two shells in turn: the second replaces the first, whose link the agent drops.
        await using var first = new IpcClient(pipe, "first", _log, new IpcClientOptions { ReconnectDelay = TimeSpan.FromSeconds(30) });
        first.Start();
        Assert.True(await first.WaitConnectedAsync(Wait));
        await using (var second = new IpcClient(pipe, "second", _log))
        {
            second.Start();
            Assert.True(await second.WaitConnectedAsync(Wait));
            await Until(() => pipe.Disposed == pipe.Accepted - 1);
            Assert.Equal(pipe.Accepted - 1, pipe.Disposed); // only the second shell's link is open
        }
        await Until(() => pipe.Disposed == pipe.Accepted);
        Assert.Equal(pipe.Accepted, pipe.Disposed);
    }

    /// <summary>Hands out the real pipe's streams and remembers each, to check its handle afterwards.</summary>
    private sealed class RecordingListener(IIpcListener inner) : IIpcListener
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<Microsoft.Win32.SafeHandles.SafePipeHandle> Handles = new();
        public string Address => inner.Address;
        public async Task<Stream> AcceptAsync(CancellationToken ct)
        {
            var s = await inner.AcceptAsync(ct);
            Handles.Enqueue(((System.IO.Pipes.PipeStream)s).SafePipeHandle);
            return s;
        }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class RecordingConnector(IIpcConnector inner) : IIpcConnector
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<Microsoft.Win32.SafeHandles.SafePipeHandle> Handles = new();
        public string Address => inner.Address;
        public async Task<Stream> ConnectAsync(TimeSpan timeout, CancellationToken ct)
        {
            var s = await inner.ConnectAsync(timeout, ct);
            Handles.Enqueue(((System.IO.Pipes.PipeStream)s).SafePipeHandle);
            return s;
        }
    }

    /// <summary>
    /// The real named pipe: 200 rounds of a shell connecting, the update asking, and the shell
    /// going away. Every pipe handle either end opened is closed again (a handle count of the
    /// whole test process is too noisy with other tests running beside it).
    /// </summary>
    [Fact]
    [SupportedOSPlatform("windows10.0.17763")]
    public async Task Connect_query_and_disconnect_over_the_real_pipe_closes_every_pipe_handle()
    {
        string name = "Couch.Tests." + Guid.NewGuid().ToString("N");
        var listener = new RecordingListener(new NamedPipeListener(name));
        await using var server = new IpcServer(listener, _log, () => new Status(false, false, "couch"), "test");
        server.Start();
        var connector = new RecordingConnector(new NamedPipeConnector(name));

        const int Rounds = 200;
        for (int i = 0; i < Rounds; i++)
        {
            await using (var shell = new IpcClient(connector, "test-shell", _log))
            {
                shell.Start();
                Assert.True(await shell.WaitConnectedAsync(Wait));
                Assert.NotNull(await IpcQuery.StatusAsync(connector, "test-update", _log, Wait));
            }
            await Until(() => !server.IsConnected);
        }

        await Until(() => listener.Handles.All(h => h.IsClosed));
        Assert.Equal(Rounds * 2, listener.Handles.Count);
        Assert.Equal(Rounds * 2, connector.Handles.Count);
        Assert.All(listener.Handles, h => Assert.True(h.IsClosed, "the agent kept a pipe instance open"));
        Assert.All(connector.Handles, h => Assert.True(h.IsClosed, "a client end was left open"));
    }

    /// <summary>
    /// The climb seen on the real agent (about 3 handles a minute with a shell connected) was not
    /// the pipe: a pool worker was retired after 20 s idle and a new one made at the next ping,
    /// each leaving a thread handle and two events until a GC. The agent keeps its workers.
    /// </summary>
    [Fact]
    public void The_agent_keeps_its_pool_workers_instead_of_retiring_and_recreating_them()
    {
        var csproj = System.Xml.Linq.XDocument.Load(Path.Combine(Repo.Root, "src", "Couch.Agent", "Couch.Agent.csproj"));
        var option = csproj.Descendants("RuntimeHostConfigurationOption")
            .SingleOrDefault(e => (string?)e.Attribute("Include") == "System.Threading.ThreadPool.ThreadsToKeepAlive");
        Assert.NotNull(option);
        Assert.True(int.Parse((string)option.Attribute("Value")!) >= 2);
    }
}

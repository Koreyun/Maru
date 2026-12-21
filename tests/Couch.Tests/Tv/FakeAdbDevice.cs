using System.Security.Cryptography;
using System.Text;
using Couch.Tv.Adb;

namespace Couch.Tests.Tv;

/// <summary>
/// A pretend adbd on the other end of the socket, entirely in memory: it parses what the
/// client writes, answers like a TV would, and records everything. No network is used.
/// </summary>
public sealed class FakeAdbDevice : Stream
{
    private readonly object _gate = new();
    private readonly List<byte> _fromClient = [];
    private readonly Queue<byte> _toClient = new();
    private readonly SemaphoreSlim _available = new(0);
    private bool _closedByDevice;
    private uint _nextRemote = 0x100;
    private byte[]? _token;

    /// <summary>Keys this TV already trusts. Empty with RequireAuth = a TV that has never seen this PC.</summary>
    public List<RSA> TrustedKeys { get; } = [];
    public bool RequireAuth { get; init; } = true;
    /// <summary>What a person at the TV does with the "Allow USB debugging?" prompt.</summary>
    public PromptAnswer Prompt { get; init; } = PromptAnswer.Ignore;
    /// <summary>Answer nothing at all (a hung TV).</summary>
    public bool Silent { get; init; }
    public bool AskForTls { get; init; }
    public uint Version { get; init; } = AdbProtocol.Version;
    public uint MaxPayload { get; init; } = AdbProtocol.MaxPayload;
    /// <summary>Hand the client at most this many bytes per read, to split messages.</summary>
    public int ReadChunk { get; init; } = int.MaxValue;
    /// <summary>The shell's output for a command, as separate WRTE packets; null = refuse to open; a never-ending command = Hang.</summary>
    public Func<string, IReadOnlyList<byte[]>?> ShellOutput { get; init; } = _ => [];
    public bool HangShell { get; init; }

    public List<AdbMessage> Received { get; } = [];
    public List<string> ShellCommands { get; } = [];
    public List<string> OfferedKeys { get; } = [];
    public bool Disposed { get; private set; }

    public enum PromptAnswer { Ignore, Allow, Close }

    public static readonly string Banner = "device::ro.product.name=HiTV;ro.product.model=Hisense;";

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        while (true)
        {
            lock (_gate)
            {
                if (_toClient.Count > 0)
                {
                    int n = Math.Min(Math.Min(buffer.Length, _toClient.Count), ReadChunk);
                    for (int i = 0; i < n; i++) buffer.Span[i] = _toClient.Dequeue();
                    return n;
                }
                if (_closedByDevice) return 0;
            }
            await _available.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        lock (_gate)
        {
            _fromClient.AddRange(buffer.ToArray());
            while (_fromClient.Count >= AdbProtocol.HeaderSize)
            {
                var h = AdbHeader.Read(_fromClient.GetRange(0, AdbProtocol.HeaderSize).ToArray());
                int total = AdbProtocol.HeaderSize + (int)h.DataLength;
                if (_fromClient.Count < total) break;
                byte[] data = _fromClient.GetRange(AdbProtocol.HeaderSize, (int)h.DataLength).ToArray();
                if (h.DataCheck != AdbProtocol.Checksum(data)) throw new InvalidOperationException("client sent a bad checksum");
                _fromClient.RemoveRange(0, total);
                var m = new AdbMessage(h.Command, h.Arg0, h.Arg1, data);
                Received.Add(m);
                if (!Silent) Answer(m);
            }
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
    {
        Write(buffer, offset, count);
        return Task.CompletedTask;
    }

    /// <summary>Bytes the device sends as they are, for header-level tests.</summary>
    public void SendRaw(byte[] bytes)
    {
        lock (_gate) foreach (byte b in bytes) _toClient.Enqueue(b);
        _available.Release();
    }

    public void Send(AdbMessage m) => SendRaw(m.Encode());

    public void CloseFromDevice()
    {
        lock (_gate) _closedByDevice = true;
        _available.Release();
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }

    private void Connected() => Send(new AdbMessage(AdbProtocol.Cnxn, Version, MaxPayload, Banner + "\0"));

    private void NewToken()
    {
        _token = RandomNumberGenerator.GetBytes(AdbAuth.TokenSize);
        Send(new AdbMessage(AdbProtocol.Auth, AdbProtocol.AuthToken, 0, _token));
    }

    private void Answer(AdbMessage m)
    {
        switch (m.Command)
        {
            case AdbProtocol.Cnxn:
                if (AskForTls) Send(new AdbMessage(AdbProtocol.Stls, 0x01000000, 0, []));
                else if (RequireAuth) NewToken();
                else Connected();
                break;
            case AdbProtocol.Auth when m.Arg0 == AdbProtocol.AuthSignature:
                if (_token is not null && TrustedKeys.Any(k => AdbAuth.Verify(k, _token, m.Data))) Connected();
                else NewToken();
                break;
            case AdbProtocol.Auth when m.Arg0 == AdbProtocol.AuthRsaPublicKey:
                OfferedKeys.Add(Encoding.UTF8.GetString(m.Data));
                if (Prompt == PromptAnswer.Allow) Connected();
                else if (Prompt == PromptAnswer.Close) CloseFromDevice();
                break;
            case AdbProtocol.Open:
            {
                string service = m.Text;
                uint local = m.Arg0;
                if (!service.StartsWith("shell:", StringComparison.Ordinal)) { Send(new AdbMessage(AdbProtocol.Clse, 0, local, [])); break; }
                string command = service["shell:".Length..];
                ShellCommands.Add(command);
                var output = ShellOutput(command);
                if (output is null) { Send(new AdbMessage(AdbProtocol.Clse, 0, local, [])); break; }
                uint remote = _nextRemote++;
                Send(new AdbMessage(AdbProtocol.Okay, remote, local, []));
                foreach (var chunk in output) Send(new AdbMessage(AdbProtocol.Wrte, remote, local, chunk));
                if (!HangShell) Send(new AdbMessage(AdbProtocol.Clse, remote, local, []));
                break;
            }
            default:
                break;
        }
    }
}

/// <summary>Hands out fake devices instead of opening sockets, and remembers where it was asked to go.</summary>
public sealed class FakeConnector(Func<FakeAdbDevice> device) : IAdbConnector
{
    public List<string> Asked { get; } = [];
    public List<FakeAdbDevice> Devices { get; } = [];
    public Exception? Fail { get; init; }

    public Task<Stream> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        lock (Asked) Asked.Add($"{host}:{port}");
        if (Fail is not null) throw Fail;
        var d = device();
        lock (Devices) Devices.Add(d);
        return Task.FromResult<Stream>(d);
    }
}

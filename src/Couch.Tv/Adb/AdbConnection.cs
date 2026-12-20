using System.Security.Cryptography;
using System.Text;

namespace Couch.Tv.Adb;

public enum AdbConnectState
{
    /// <summary>The TV accepted this PC; shell commands can be sent.</summary>
    Connected,
    /// <summary>The TV has not allowed this PC (yet): its permission prompt is showing, or was declined.</summary>
    Unauthorized,
    /// <summary>Nothing answered at the address (TV off, wrong address, network debugging off).</summary>
    Unreachable,
    /// <summary>Something answered but the conversation went wrong.</summary>
    Failed,
}

public sealed record AdbConnectResult(AdbConnectState State, string Detail)
{
    public bool Connected => State == AdbConnectState.Connected;
}

/// <summary>What a shell command printed. Ok = it ran to the end (adb's old shell has no exit code).</summary>
public sealed record AdbShellResult(bool Ok, string Output, string Error = "");

/// <summary>
/// One adb conversation over a stream (a TCP socket to the TV, or a fake in tests): the
/// CNXN/AUTH handshake, then "shell:" streams. Written from the public protocol description
/// (protocol.txt and the adb AUTH notes); no adb source is used. Not thread-safe: one
/// caller at a time.
/// </summary>
public sealed class AdbConnection(Stream stream) : IDisposable
{
    private readonly byte[] _header = new byte[AdbProtocol.HeaderSize];
    private uint _nextLocalId = 1;

    /// <summary>The device's protocol version from its CNXN; 0 until connected.</summary>
    public uint PeerVersion { get; private set; }
    public uint PeerMaxPayload { get; private set; } = AdbProtocol.MaxPayloadLegacy;
    /// <summary>The device's banner, e.g. "device::ro.product.name=...;".</summary>
    public string Banner { get; private set; } = "";

    /// <summary>
    /// Sends CNXN and answers AUTH: first by signing the device's token with the key; if the
    /// device does not know the key it sends another token, and the public key is offered
    /// instead, which makes the TV show its "Allow USB debugging?" prompt. Waits up to
    /// replyTimeout for each answer, and up to authWait for someone to choose Allow.
    /// </summary>
    public async Task<AdbConnectResult> HandshakeAsync(RSA key, string publicKeyText, TimeSpan replyTimeout, TimeSpan authWait, CancellationToken ct = default)
    {
        await WriteAsync(new AdbMessage(AdbProtocol.Cnxn, AdbProtocol.Version, AdbProtocol.MaxPayload, "host::\0"), ct).ConfigureAwait(false);
        bool signed = false, offeredKey = false;
        while (true)
        {
            AdbMessage m;
            try { m = await ReadAsync(offeredKey ? authWait : replyTimeout, ct).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                return offeredKey
                    ? new(AdbConnectState.Unauthorized, $"the TV did not allow this PC within {Seconds(authWait)} s (its permission prompt may still be showing)")
                    : new(AdbConnectState.Failed, $"the TV did not answer the adb handshake within {Seconds(replyTimeout)} s");
            }
            catch (EndOfStreamException)
            {
                return offeredKey
                    ? new(AdbConnectState.Unauthorized, "the TV closed the connection after asking for permission (was Allow declined?)")
                    : new(AdbConnectState.Failed, "the TV closed the connection during the adb handshake");
            }

            switch (m.Command)
            {
                case AdbProtocol.Cnxn:
                    PeerVersion = m.Arg0;
                    PeerMaxPayload = Math.Min(m.Arg1, AdbProtocol.MaxPayload);
                    Banner = m.Text;
                    return new(AdbConnectState.Connected, $"connected ({Banner})");
                case AdbProtocol.Auth when m.Arg0 == AdbProtocol.AuthToken:
                    if (!signed)
                    {
                        signed = true;
                        await WriteAsync(new AdbMessage(AdbProtocol.Auth, AdbProtocol.AuthSignature, 0, AdbAuth.Sign(key, m.Data)), ct).ConfigureAwait(false);
                    }
                    else if (!offeredKey)
                    {
                        offeredKey = true;
                        await WriteAsync(new AdbMessage(AdbProtocol.Auth, AdbProtocol.AuthRsaPublicKey, 0, publicKeyText + "\0"), ct).ConfigureAwait(false);
                    }
                    else return new(AdbConnectState.Unauthorized, "the TV refused this PC's key");
                    break;
                case AdbProtocol.Stls:
                    return new(AdbConnectState.Failed, "the TV wants an encrypted (wireless debugging) connection, which the built-in client does not support; use TvAdbClient adb.exe");
                default:
                    break; // nothing else is expected before CNXN; ignore it
            }
        }
    }

    /// <summary>Runs "shell:command" and collects its output until the device closes the stream.</summary>
    public async Task<AdbShellResult> ShellAsync(string command, TimeSpan timeout, CancellationToken ct = default)
    {
        if (PeerVersion == 0) throw new InvalidOperationException("not connected");
        byte[] open = Encoding.UTF8.GetBytes("shell:" + command + "\0");
        if (open.Length > PeerMaxPayload) return new(false, "", $"command is {open.Length} bytes, the TV accepts at most {PeerMaxPayload}");

        uint local = _nextLocalId++;
        uint remote = 0;
        var output = new MemoryStream();
        DateTime deadline = DateTime.UtcNow + timeout;
        await WriteAsync(new AdbMessage(AdbProtocol.Open, local, 0, open), ct).ConfigureAwait(false);
        while (true)
        {
            AdbMessage m;
            try
            {
                TimeSpan left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) throw new TimeoutException();
                m = await ReadAsync(left, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return new(false, Text(output), $"the command did not finish within {Seconds(timeout)} s");
            }
            catch (EndOfStreamException)
            {
                return new(false, Text(output), "the TV closed the connection before the command finished");
            }

            if ((m.Command is AdbProtocol.Okay or AdbProtocol.Wrte or AdbProtocol.Clse) && m.Arg1 != local) continue; // another stream
            switch (m.Command)
            {
                case AdbProtocol.Okay:
                    remote = m.Arg0;
                    break;
                case AdbProtocol.Wrte:
                    if (remote == 0) remote = m.Arg0;
                    output.Write(m.Data);
                    await WriteAsync(new AdbMessage(AdbProtocol.Okay, local, m.Arg0, []), ct).ConfigureAwait(false);
                    break;
                case AdbProtocol.Clse:
                    if (remote == 0) return new(false, "", "the TV refused to open a shell");
                    await WriteAsync(new AdbMessage(AdbProtocol.Clse, local, remote, []), ct).ConfigureAwait(false);
                    return new(true, Text(output));
                default:
                    break;
            }
        }
    }

    public async Task WriteAsync(AdbMessage m, CancellationToken ct)
    {
        await stream.WriteAsync(m.Encode(), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads one message, or throws TimeoutException / EndOfStreamException. The data checksum
    /// is checked when the device speaks the oldest protocol version, which still sends it.
    /// </summary>
    public async Task<AdbMessage> ReadAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await stream.ReadExactlyAsync(_header, cts.Token).ConfigureAwait(false);
            var h = AdbHeader.Read(_header);
            if (h.DataLength > AdbProtocol.MaxPayload) throw new AdbProtocolException($"adb message of {h.DataLength} bytes is larger than allowed");
            var data = new byte[h.DataLength];
            if (data.Length > 0) await stream.ReadExactlyAsync(data, cts.Token).ConfigureAwait(false);
            if (PeerVersion != 0 && PeerVersion < AdbProtocol.Version && h.DataCheck != AdbProtocol.Checksum(data))
                throw new AdbProtocolException($"adb {AdbProtocol.Name(h.Command)} data checksum does not match");
            return new AdbMessage(h.Command, h.Arg0, h.Arg1, data);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
    }

    public void Dispose() => stream.Dispose();

    private static string Text(MemoryStream s) => Encoding.UTF8.GetString(s.GetBuffer(), 0, (int)s.Length);
    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
}

using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Couch.Core.Ipc;

/// <summary>The pipe carried bad data: a frame too large, cut short, or not a message.</summary>
public sealed class IpcProtocolException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Messages to bytes and back. A frame is a 4-byte little-endian length followed by that many
/// bytes of UTF-8 JSON (one message). Frames above MaxFrameBytes are refused on both sides.
/// </summary>
public static class IpcCodec
{
    public const int MaxFrameBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private static readonly Dictionary<string, Type> Types = new Type[]
    {
        typeof(Hello), typeof(Welcome), typeof(Reject), typeof(Ping), typeof(Pong),
        typeof(ShowYourself), typeof(Hide), typeof(Status), typeof(StatusRequest),
        typeof(GameStarted), typeof(GameEnded), typeof(PlayerChanged), typeof(UserChoseExit), typeof(UserChoseDesk), typeof(UpdateFromCouch),
        typeof(ShowQuickMenu), typeof(ShowPage), typeof(OpenItem),
        typeof(CoverForGame), typeof(GameCovered), typeof(ReleaseGameCover),
        typeof(ShellCrashed), typeof(PowerRequest),
        typeof(ToggleMouseMode), typeof(MouseModeChanged), typeof(TvVolumeRequest), typeof(ToggleFpsCounter), typeof(FpsCounterChanged),
        typeof(NowPlayingRequest), typeof(NowPlayingStatus), typeof(MediaControl), typeof(MusicTaken),
        typeof(RemotePress), typeof(TvLeftPc), typeof(RemoteText), typeof(RemotePaired), typeof(RemotePairingRequest), typeof(RemotePairingCode), typeof(RemotePairingEnd), typeof(RemoteVolumeAvailable),
    }.ToDictionary(t => t.Name, StringComparer.Ordinal);

    /// <summary>The message types this build understands, by wire name.</summary>
    public static IReadOnlyCollection<string> KnownTypes => Types.Keys;

    public static byte[] Encode(IpcMessage message)
    {
        var type = message.GetType();
        if (!Types.ContainsKey(type.Name)) throw new ArgumentException($"{type.Name} is not a message that can be sent", nameof(message));
        var node = JsonSerializer.SerializeToNode(message, type, Options)!.AsObject();
        node.Insert(0, "type", type.Name);
        return JsonSerializer.SerializeToUtf8Bytes(node, Options);
    }

    public static IpcMessage Decode(ReadOnlySpan<byte> json)
    {
        JsonObject node;
        string name;
        try
        {
            node = JsonNode.Parse(json) as JsonObject ?? throw new IpcProtocolException("a frame is not a JSON object");
            // A name said twice throws ArgumentException here, as the object is first read
            // (not a JsonException): the shell's reader ended for good on anything but a
            // protocol error, so every way a frame can be bad becomes one.
            if (node["type"] is not JsonValue typeValue || !typeValue.TryGetValue(out string? typeName) || string.IsNullOrEmpty(typeName))
                throw new IpcProtocolException("a frame has no \"type\"");
            name = typeName;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            throw new IpcProtocolException("a frame is not valid JSON: " + ex.Message, ex);
        }
        if (!Types.TryGetValue(name, out var type)) return new UnknownMessage(name);
        try
        {
            node.Remove("type");
            return (IpcMessage)(node.Deserialize(type, Options) ?? throw new IpcProtocolException($"{name} could not be read"));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException)
        {
            throw new IpcProtocolException($"{name} could not be read: {ex.Message}", ex);
        }
    }

    public static async Task WriteFrameAsync(Stream stream, byte[] payload, CancellationToken ct)
    {
        if (payload.Length > MaxFrameBytes) throw new IpcProtocolException($"a frame of {payload.Length} bytes is over the {MaxFrameBytes}-byte limit");
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        payload.CopyTo(frame, 4);
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The next frame's payload, or null when the other side closed cleanly between frames.</summary>
    public static async Task<byte[]?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[4];
        int got = await ReadFullyAsync(stream, header, ct).ConfigureAwait(false);
        if (got == 0) return null;
        if (got < 4) throw new IpcProtocolException("the pipe closed in the middle of a frame header");
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > MaxFrameBytes) throw new IpcProtocolException($"a frame says it is {length} bytes; the limit is {MaxFrameBytes}");
        var payload = new byte[length];
        if (await ReadFullyAsync(stream, payload, ct).ConfigureAwait(false) < length)
            throw new IpcProtocolException("the pipe closed in the middle of a frame");
        return payload;
    }

    private static async Task<int> ReadFullyAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}

using System.Buffers.Binary;
using System.Text;

namespace Couch.Tv.Adb;

/// <summary>
/// The adb wire protocol's constants, from Android's public protocol description
/// (system/core/adb/protocol.txt): every message is a 24-byte header of six little-endian
/// uint32 fields followed by data_length bytes of payload.
/// </summary>
public static class AdbProtocol
{
    public const uint Cnxn = 0x4e584e43; // "CNXN"
    public const uint Auth = 0x48545541; // "AUTH"
    public const uint Open = 0x4e45504f; // "OPEN"
    public const uint Okay = 0x59414b4f; // "OKAY"
    public const uint Clse = 0x45534c43; // "CLSE"
    public const uint Wrte = 0x45545257; // "WRTE"
    public const uint Stls = 0x534c5453; // "STLS": the device wants TLS (wireless debugging pairing)

    /// <summary>Protocol version Couch speaks; from this version on the data checksum is optional.</summary>
    public const uint Version = 0x01000001;

    /// <summary>The oldest version, whose devices still check the data checksum.</summary>
    public const uint VersionMin = 0x01000000;

    /// <summary>Largest payload Couch accepts (what it tells the device in CNXN).</summary>
    public const uint MaxPayload = 256 * 1024;

    /// <summary>Largest payload of the oldest devices; used until the device says otherwise.</summary>
    public const uint MaxPayloadLegacy = 4096;

    public const int HeaderSize = 24;

    // AUTH arg0
    public const uint AuthToken = 1;
    public const uint AuthSignature = 2;
    public const uint AuthRsaPublicKey = 3;

    /// <summary>The "crc32" field: despite its name, adb sends the plain sum of the payload bytes.</summary>
    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        foreach (byte b in data) sum += b;
        return sum;
    }

    public static string Name(uint command) => command switch
    {
        Cnxn => "CNXN", Auth => "AUTH", Open => "OPEN", Okay => "OKAY",
        Clse => "CLSE", Wrte => "WRTE", Stls => "STLS",
        _ => "0x" + command.ToString("x8", System.Globalization.CultureInfo.InvariantCulture),
    };
}

/// <summary>One adb message: header fields plus payload.</summary>
public sealed record AdbMessage(uint Command, uint Arg0, uint Arg1, byte[] Data)
{
    public AdbMessage(uint command, uint arg0, uint arg1, string text)
        : this(command, arg0, arg1, Encoding.UTF8.GetBytes(text)) { }

    /// <summary>Payload as text, without the trailing NUL that adb puts on strings.</summary>
    public string Text => Encoding.UTF8.GetString(Data).TrimEnd('\0');

    /// <summary>Header followed by payload, ready to write to the socket.</summary>
    public byte[] Encode()
    {
        var bytes = new byte[AdbProtocol.HeaderSize + Data.Length];
        var h = new AdbHeader(Command, Arg0, Arg1, (uint)Data.Length, AdbProtocol.Checksum(Data), Command ^ 0xFFFFFFFF);
        h.WriteTo(bytes);
        Data.CopyTo(bytes, AdbProtocol.HeaderSize);
        return bytes;
    }

    public override string ToString() => $"{AdbProtocol.Name(Command)}({Arg0:x}, {Arg1:x}, {Data.Length} bytes)";
}

/// <summary>The 24-byte header.</summary>
public readonly record struct AdbHeader(uint Command, uint Arg0, uint Arg1, uint DataLength, uint DataCheck, uint Magic)
{
    public void WriteTo(Span<byte> b)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(b[0..], Command);
        BinaryPrimitives.WriteUInt32LittleEndian(b[4..], Arg0);
        BinaryPrimitives.WriteUInt32LittleEndian(b[8..], Arg1);
        BinaryPrimitives.WriteUInt32LittleEndian(b[12..], DataLength);
        BinaryPrimitives.WriteUInt32LittleEndian(b[16..], DataCheck);
        BinaryPrimitives.WriteUInt32LittleEndian(b[20..], Magic);
    }

    /// <summary>Reads a header; throws AdbProtocolException if the magic field does not match.</summary>
    public static AdbHeader Read(ReadOnlySpan<byte> b)
    {
        if (b.Length < AdbProtocol.HeaderSize) throw new AdbProtocolException("short adb header");
        var h = new AdbHeader(
            BinaryPrimitives.ReadUInt32LittleEndian(b[0..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[12..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[16..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[20..]));
        if (h.Magic != (h.Command ^ 0xFFFFFFFF))
            throw new AdbProtocolException($"bad adb header: magic {h.Magic:x8} does not match command {h.Command:x8}");
        return h;
    }
}

public sealed class AdbProtocolException(string message) : Exception(message);

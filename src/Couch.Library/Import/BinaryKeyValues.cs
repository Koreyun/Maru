using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Couch.Library.Import;

/// <summary>
/// Valve's binary KeyValues, as Steam writes inside appcache\appinfo.vdf. Each entry is a type
/// byte, a key, then the value: 0x00 a nested block (closed by 0x08), 0x01 a UTF-8 string,
/// 0x02 an int32, 0x03 a float32, 0x07 a uint64, 0x0A an int64, 0x08 (or 0x0B) the end of
/// the block. Keys are null-terminated UTF-8, or, in appinfo.vdf version 29, a uint32 index
/// into a string table at the end of the file. Values become <see cref="KvNode"/> strings
/// (numbers in invariant culture), so the same lookups work as for the text format.
/// </summary>
public static class BinaryKeyValues
{
    private const byte TypeNone = 0x00, TypeString = 0x01, TypeInt32 = 0x02, TypeFloat32 = 0x03, TypePointer = 0x04,
        TypeWideString = 0x05, TypeColor = 0x06, TypeUInt64 = 0x07, TypeEnd = 0x08, TypeInt64 = 0x0A, TypeAlternateEnd = 0x0B;

    /// <summary>
    /// Reads one block of entries starting at <paramref name="offset"/> into <paramref name="parent"/>,
    /// up to its end marker. Throws <see cref="FormatException"/> on anything it does not know,
    /// and never reads past <paramref name="end"/>.
    /// </summary>
    public static int ReadBlock(ReadOnlySpan<byte> data, int offset, int end, KvNode parent, IReadOnlyList<string>? strings, int depth = 0)
    {
        if (depth > 64) throw new FormatException("blocks nested too deeply");
        int p = offset;
        while (true)
        {
            if (p >= end) throw new FormatException($"the block starting at {offset} has no end");
            byte type = data[p++];
            if (type is TypeEnd or TypeAlternateEnd) return p;
            string key = ReadKey(data, ref p, end, strings);
            switch (type)
            {
                case TypeNone:
                    var node = new KvNode(key);
                    parent.Children.Add(node);
                    p = ReadBlock(data, p, end, node, strings, depth + 1);
                    break;
                case TypeString:
                    parent.Children.Add(new KvNode(key, ReadCString(data, ref p, end)));
                    break;
                case TypeInt32 or TypePointer or TypeColor:
                    Need(p, 4, end);
                    parent.Children.Add(new KvNode(key, BinaryPrimitives.ReadInt32LittleEndian(data[p..]).ToString(CultureInfo.InvariantCulture)));
                    p += 4;
                    break;
                case TypeFloat32:
                    Need(p, 4, end);
                    parent.Children.Add(new KvNode(key, BinaryPrimitives.ReadSingleLittleEndian(data[p..]).ToString(CultureInfo.InvariantCulture)));
                    p += 4;
                    break;
                case TypeUInt64:
                    Need(p, 8, end);
                    parent.Children.Add(new KvNode(key, BinaryPrimitives.ReadUInt64LittleEndian(data[p..]).ToString(CultureInfo.InvariantCulture)));
                    p += 8;
                    break;
                case TypeInt64:
                    Need(p, 8, end);
                    parent.Children.Add(new KvNode(key, BinaryPrimitives.ReadInt64LittleEndian(data[p..]).ToString(CultureInfo.InvariantCulture)));
                    p += 8;
                    break;
                case TypeWideString:
                    // UTF-16, two zero bytes at the end. Not seen in appinfo.vdf, read for completeness.
                    int start = p;
                    while (true)
                    {
                        Need(p, 2, end);
                        if (data[p] == 0 && data[p + 1] == 0) break;
                        p += 2;
                    }
                    parent.Children.Add(new KvNode(key, Encoding.Unicode.GetString(data[start..p])));
                    p += 2;
                    break;
                default:
                    throw new FormatException($"unknown value type 0x{type:X2} at {p - 1}");
            }
        }
    }

    private static string ReadKey(ReadOnlySpan<byte> data, ref int p, int end, IReadOnlyList<string>? strings)
    {
        if (strings is null) return ReadCString(data, ref p, end);
        Need(p, 4, end);
        int index = BinaryPrimitives.ReadInt32LittleEndian(data[p..]);
        p += 4;
        if (index < 0 || index >= strings.Count) throw new FormatException($"key index {index} is outside the string table ({strings.Count})");
        return strings[index];
    }

    internal static string ReadCString(ReadOnlySpan<byte> data, ref int p, int end)
    {
        int zero = data[p..end].IndexOf((byte)0);
        if (zero < 0) throw new FormatException($"a string at {p} is not closed");
        string s = Encoding.UTF8.GetString(data.Slice(p, zero));
        p += zero + 1;
        return s;
    }

    private static void Need(int p, int count, int end)
    {
        if (p + count > end) throw new FormatException($"the file ends inside a value at {p}");
    }
}

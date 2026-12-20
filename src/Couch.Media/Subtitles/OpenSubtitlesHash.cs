using System.Buffers.Binary;
using System.Globalization;

namespace Couch.Media.Subtitles;

/// <summary>
/// The OpenSubtitles "moviehash" of a video file (OSHash, opensubtitles.github.io/oshash): the
/// file's size plus the first and the last 64 KiB read as little-endian unsigned 64-bit numbers,
/// all added with wrap-around, written as 16 lowercase hex digits. Two files with the same hash
/// are, in practice, the same release, which is why a hash match is the best subtitle there is.
/// Only 128 KiB of the file is read, however big it is.
/// </summary>
public static class OpenSubtitlesHash
{
    /// <summary>The size of each end that is read.</summary>
    public const int ChunkSize = 64 * 1024;

    /// <summary>The hash of a file, or null when it cannot be read or is smaller than two chunks.</summary>
    public static string? OfFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
            return Compute(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The hash of a seekable stream (its whole length), or null when it is shorter than two chunks.</summary>
    public static string? Compute(Stream stream)
    {
        long length = stream.Length;
        // The algorithm reads two separate ends; a shorter file has no defined hash.
        if (length < 2L * ChunkSize) return null;
        ulong hash = unchecked((ulong)length);
        var buffer = new byte[ChunkSize];
        stream.Seek(0, SeekOrigin.Begin);
        ReadExactly(stream, buffer);
        hash = unchecked(hash + Sum(buffer));
        stream.Seek(length - ChunkSize, SeekOrigin.Begin);
        ReadExactly(stream, buffer);
        hash = unchecked(hash + Sum(buffer));
        return Format(hash);
    }

    /// <summary>16 lowercase hex digits, zero-padded: what the API's moviehash parameter takes.</summary>
    public static string Format(ulong hash) => hash.ToString("x16", CultureInfo.InvariantCulture);

    private static ulong Sum(ReadOnlySpan<byte> chunk)
    {
        ulong sum = 0;
        for (int i = 0; i + 8 <= chunk.Length; i += 8)
            sum = unchecked(sum + BinaryPrimitives.ReadUInt64LittleEndian(chunk.Slice(i, 8)));
        return sum;
    }

    private static void ReadExactly(Stream stream, byte[] buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0) throw new EndOfStreamException("the file ended before 64 KiB could be read");
            read += n;
        }
    }
}

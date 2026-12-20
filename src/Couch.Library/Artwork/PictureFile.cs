namespace Couch.Library.Artwork;

/// <summary>
/// Pictures kept on this PC, written whole or not at all: beside the name first, then moved onto
/// it. Written straight to its name, one cut off half way (the disk full, Maru closed) stood there
/// for good, because a picture already there is never fetched again.
/// </summary>
internal static class PictureFile
{
    public static async Task WriteAsync(string target, byte[] bytes, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string part = target + ".part";
        try
        {
            await File.WriteAllBytesAsync(part, bytes, cancel).ConfigureAwait(false);
            File.Move(part, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(part); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>The picture is there and holds something (an empty file was a write cut off before this rule).</summary>
    public static bool IsWhole(string path) => new FileInfo(path) is { Exists: true, Length: > 0 };
}

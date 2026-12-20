using System.Security.Cryptography;
using System.Text;
using Couch.Library.Artwork;

namespace Couch.Library.Games;

/// <summary>
/// Keeps a picture the person chose for a game (Edit game, P4): one of the online choices
/// (<see cref="IArtworkChoices"/>) is downloaded into the game's artwork folder as
/// chosen-&lt;kind&gt;-&lt;hash&gt;, beside the scan's own cover.jpg and the rest, so a later scan
/// never writes over it; a picture already on this PC (in the game's folder, or picked at the
/// desk) is used where it is. The screens only ever show local files.
/// </summary>
public sealed class ChosenArtwork(HttpClient http, string directory)
{
    /// <summary>The local file for <paramref name="source"/>, or null when it could not be fetched.</summary>
    public async Task<string?> KeepAsync(Game game, ArtworkKind kind, string source, CancellationToken cancel = default)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
            return File.Exists(source) ? source : null;
        string folder = Path.Combine(directory, string.Concat(game.Id.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)));
        string ext = Path.GetExtension(uri.AbsolutePath) is { Length: > 1 and <= 5 } e ? e : ".jpg";
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..10];
        string target = Path.Combine(folder, $"chosen-{kind.ToString().ToLowerInvariant()}-{hash}{ext}");
        if (PictureFile.IsWhole(target)) return target;
        try
        {
            using var response = await http.GetAsync(uri, cancel).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
            await PictureFile.WriteAsync(target, bytes, cancel).ConfigureAwait(false);
            return target;
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { return null; }
    }

    /// <summary>Pictures in the game's own folder (its top level and one folder down), for "a file in the game's folder".</summary>
    public static IReadOnlyList<string> InGameFolder(Game game, int max = 24)
    {
        if (game.InstallDirectory is not { Length: > 0 } dir || !Directory.Exists(dir)) return [];
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true };
            return [.. Directory.EnumerateFiles(dir, "*", options)
                .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Take(max)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The picture files Maru can show.</summary>
    public static readonly IReadOnlyList<string> Extensions = [".jpg", ".jpeg", ".png", ".webp"];
}

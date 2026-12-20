using Couch.Library.Games;

namespace Couch.Library.Artwork;

/// <summary>
/// Downloads online images into %LOCALAPPDATA%\Maru\artwork\&lt;game id&gt;\ so the Shell
/// only ever shows local files. Local paths pass through untouched; a failed download
/// leaves that image empty.
/// </summary>
public sealed class ArtworkCache
{
    private readonly HttpClient _http;
    private readonly string _directory;

    public ArtworkCache(HttpClient http, string directory)
    {
        _http = http;
        _directory = directory;
    }

    /// <summary>
    /// Images so far that could not be fetched or saved for a reason that passes (no network, no
    /// answer in time, the server's trouble, a file in use), as against one that is not there. The
    /// enricher writes a game down as asked only when this did not move.
    /// </summary>
    public int Unsettled { get; private set; }

    private void Note(System.Net.HttpStatusCode status)
    {
        if (Passes(status)) Unsettled++;
    }

    /// <summary>The server's trouble, which passes, as against "not there".</summary>
    private static bool Passes(System.Net.HttpStatusCode status) =>
        (int)status >= 500 || status is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.RequestTimeout;

    /// <summary>How often screenshots were held up (no network, the server's trouble, the disk). Apart from
    /// <see cref="Unsettled"/>: the store need not be asked again, only the pictures.</summary>
    public int ScreenshotsHeldUp { get; private set; }

    public static string DefaultDirectory(Couch.Core.IO.IAppPaths paths) => Path.Combine(paths.DataDirectory, "artwork");

    public async Task<GameArtwork> StoreAsync(Game game, GameArtwork art, CancellationToken cancel = default)
    {
        string folder = Path.Combine(_directory, string.Concat(game.Id.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)));
        async Task<string?> One(string? source, string kind)
        {
            if (source is null || !Uri.TryCreate(source, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http")) return source;
            string ext = Path.GetExtension(uri.AbsolutePath) is { Length: > 1 and <= 5 } e ? e : ".jpg";
            string target = Path.Combine(folder, kind + ext);
            try
            {
                using var response = await _http.GetAsync(uri, cancel).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) { Note(response.StatusCode); return null; }
                byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
                await PictureFile.WriteAsync(target, bytes, cancel).ConfigureAwait(false);
                return target;
            }
            // No network, or no answer in time: that image stays empty; the next scan tries again.
            catch (HttpRequestException) { Unsettled++; return null; }
            catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { Unsettled++; return null; }
            // The file is in use (the shell drawing it, a virus scanner) or the disk is full: the
            // same. Thrown on, it ended the whole online look after the "already asked" ledger
            // was saved, so every game looked at in that run waited days to be asked again.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Unsettled++; return null; }
        }
        return new GameArtwork(
            await One(art.Cover, "cover").ConfigureAwait(false),
            await One(art.Hero, "hero").ConfigureAwait(false),
            await One(art.Logo, "logo").ConfigureAwait(false),
            await One(art.Icon, "icon").ConfigureAwait(false),
            await One(art.Header, "header").ConfigureAwait(false));
    }

    /// <summary>
    /// Downloads a game's screenshots into its folder (shot1.jpg ...), keeping a file already
    /// there. Local paths are returned as they are; a picture that is not there is left out. One that
    /// could not be fetched for a reason that passes stays as its address, and so do the rest after
    /// it (<see cref="ScreenshotsHeldUp"/>): a later look asks for them again.
    /// </summary>
    public async Task<IReadOnlyList<string>> StoreScreenshotsAsync(Game game, IReadOnlyList<string> urls, CancellationToken cancel = default)
    {
        string folder = Path.Combine(_directory, string.Concat(game.Id.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)));
        var result = new List<string>();
        bool heldUp = false;
        for (int i = 0; i < urls.Count; i++)
        {
            string source = urls[i];
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
            {
                result.Add(source);
                continue;
            }
            string ext = Path.GetExtension(uri.AbsolutePath) is { Length: > 1 and <= 5 } e ? e : ".jpg";
            // The first number no other picture of this list has: one left out earlier moved the rest up.
            int n = i + 1;
            string target = Path.Combine(folder, $"shot{n}{ext}");
            while (urls.Contains(target, StringComparer.OrdinalIgnoreCase) || result.Contains(target, StringComparer.OrdinalIgnoreCase)) target = Path.Combine(folder, $"shot{++n}{ext}");
            if (PictureFile.IsWhole(target)) { result.Add(target); continue; }
            if (heldUp) { result.Add(source); continue; }
            void Later() { heldUp = true; ScreenshotsHeldUp++; result.Add(source); }
            try
            {
                using var response = await _http.GetAsync(uri, cancel).ConfigureAwait(false);
                if (Passes(response.StatusCode)) { Later(); continue; }
                if (!response.IsSuccessStatusCode) continue;
                byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
                await PictureFile.WriteAsync(target, bytes, cancel).ConfigureAwait(false);
                result.Add(target);
            }
            catch (HttpRequestException) { Later(); }
            catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { Later(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Later(); }
        }
        return result;
    }
}

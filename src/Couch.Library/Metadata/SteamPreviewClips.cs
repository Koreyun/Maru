using Couch.Core.Logging;
using Couch.Core.Previews;
using Serilog;

namespace Couch.Library.Metadata;

/// <summary>
/// A Steam game's preview trailer on disk: from the preview
/// cache when it was downloaded before; else, only with <c>online</c> (settings Previews and
/// Steam store details both on), the store's answer for the game (the same cached appdetails the
/// library's Steam details use, asked once if missing), its smallest trailer file
/// (SteamTrailers.Smallest), downloaded from Steam's servers into the cache within its budget.
/// One download at a time; one that is cut off leaves only a ".part" that is never played.
/// </summary>
public sealed class SteamPreviewClips(HttpClient http, SteamStoreCache answers, PreviewCache cache, ILogger log)
{
    /// <summary>A trailer larger than this is not downloaded (micro-trailers at 480 are a few MB).</summary>
    public long MaxBytes { get; init; } = 60L * 1024 * 1024;

    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>The cache key for a game: "steam:1145360".</summary>
    public static string KeyFor(string appId) => "steam:" + appId;

    /// <summary>The trailer's file, or null (none, offline, too big, or it failed: logged).</summary>
    public async Task<string?> ClipFor(string appId, bool online, CancellationToken ct)
    {
        string key = KeyFor(appId);
        if (cache.Find(key) is { } hit)
        {
            cache.Touch(hit);
            return hit;
        }
        if (!online) return null;
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (cache.Find(key) is { } again) return again;
            string url = $"{SteamStoreClient.StoreBase}appdetails?appids={Uri.EscapeDataString(appId)}&l=english";
            string? body = answers.Get(url);
            if (body is null || !SteamStoreCache.IsAnswer(body))
            {
                using var r = await http.GetAsync(url, ct).ConfigureAwait(false);
                if (!r.IsSuccessStatusCode) { log.Line($"preview: the Steam store answered {(int)r.StatusCode} for {appId}; no preview"); return null; }
                body = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!SteamStoreCache.IsAnswer(body)) { log.Line($"preview: the Steam store's answer for {appId} was not one it gives; no preview"); return null; }
                answers.Put(url, body);
            }
            if (SteamTrailers.Smallest(SteamTrailers.Parse(appId, body)) is not { } pick)
            {
                log.Line($"preview: the Steam store lists no downloadable trailer for {appId}");
                return null;
            }
            return await Download(key, pick, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.Line($"preview: no trailer for {appId} ({ex.GetType().Name}: {ex.Message})");
            return null;
        }
        finally { _one.Release(); }
    }

    private async Task<string?> Download(string key, SteamTrailerFile pick, CancellationToken ct)
    {
        string path = cache.PathFor(key, "." + pick.Container);
        string part = path + PreviewCache.PartSuffix;
        Directory.CreateDirectory(cache.Directory);
        using var response = await http.GetAsync(pick.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) { log.Line($"preview: Steam's server answered {(int)response.StatusCode} for {key}'s trailer"); return null; }
        long limit = Math.Min(MaxBytes, cache.BudgetBytes);
        if (response.Content.Headers.ContentLength is long length && length > limit)
        {
            log.Line($"preview: {key}'s trailer is {length / 1048576.0:0.0} MB, more than the {limit / 1048576.0:0} MB allowed; not downloaded");
            return null;
        }
        long total = 0;
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = File.Create(part))
            {
                var buffer = new byte[81920];
                int n;
                while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > limit) { log.Line($"preview: {key}'s trailer passed {limit / 1048576.0:0} MB; stopped"); return null; }
                    await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                }
            }
            File.Move(part, path, overwrite: true);
            cache.Touch(path);
            foreach (var gone in cache.Trim(keep: path)) log.Line($"preview: removed {Path.GetFileName(gone)} to keep within the {cache.BudgetBytes / 1048576} MB budget (setting PreviewCacheMb)");
            log.Line($"preview: downloaded {key}'s trailer ({pick.Container} {pick.Quality}, {total / 1048576.0:0.0} MB) from {new Uri(pick.Url).Host}");
            return path;
        }
        finally
        {
            try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { }
        }
    }
}

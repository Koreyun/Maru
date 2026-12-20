using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Media.Metadata;
using Couch.Media.Plex;
using Serilog;

namespace Couch.Shell.Pages.Plex;

/// <summary>
/// Title logos for Plex films and shows. A media folder's title gets its logo from TMDB when it
/// is matched (MediaMatcher); a Plex title had none at all, so the Watch shelf showed X-Men as
/// plain text and Blade Runner 2049 (a file on this PC) as its logo (seen on a TV, 2026-12-14). The
/// server says which TMDB title each one is (its Guid list); the logo is asked of TMDB once per
/// title and kept in plex\logos.json ("" for a title TMDB has no logo for).
/// </summary>
public sealed class PlexLogos
{
    private readonly string? _file;
    private readonly Dictionary<string, string> _known;
    private readonly object _gate = new();
    private Task _fetching = Task.CompletedTask;

    public PlexLogos(string? file)
    {
        _file = file;
        _known = Read(file);
    }

    /// <summary>Shared by every server's library.</summary>
    public static PlexLogos Shared { get; set; } = new(null);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>TMDB with the key the media folders' matching uses (saved in Settings, built in, user-secrets); null without one.</summary>
    public static IMetadataClient? Tmdb(ILogger log)
    {
        var tmdb = TmdbOptions.Resolve(Couch.Shell.Pages.Settings.ApiKeyAccess.Store(), TmdbOptions.UserSecrets());
        return tmdb.HasKey ? new TmdbClient(Http, tmdb, log) : null;
    }

    /// <summary>A title's logo has arrived (from any thread).</summary>
    public event Action? Changed;

    /// <summary>"movie:603" or "tv:1399".</summary>
    public static string Key(PlexItem item) => (item.Type == "show" ? "tv:" : "movie:") + item.TmdbId;

    /// <summary>The logo's address; "" when TMDB has none; null when not asked yet (or no TMDB id).</summary>
    public string? Get(PlexItem item)
    {
        if (item.TmdbId is null) return null;
        lock (_gate) return _known.GetValueOrDefault(Key(item));
    }

    /// <summary>Asks TMDB for the logos not known yet, one title at a time, after any asking still running.</summary>
    public Task FetchAsync(IEnumerable<PlexItem> items, Func<IMetadataClient?> client, ILogger log, CancellationToken ct = default)
    {
        List<PlexItem> missing;
        lock (_gate)
        {
            missing = [.. items.Where(i => i.TmdbId is not null && (i.Type is "movie" or "show") && !_known.ContainsKey(Key(i)))
                .GroupBy(Key).Select(g => g.First())];
            if (missing.Count == 0) return _fetching;
            var before = _fetching;
            return _fetching = Task.Run(async () =>
            {
                await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); // how the last asking ended is its own matter
                await Fetch(missing, client, log, ct).ConfigureAwait(false);
            }, ct);
        }
    }

    private async Task Fetch(List<PlexItem> missing, Func<IMetadataClient?> client, ILogger log, CancellationToken ct)
    {
        lock (_gate) missing.RemoveAll(i => _known.ContainsKey(Key(i)));
        if (missing.Count == 0 || client() is not { } tmdb || tmdb is OfflineMetadataClient)
        {
            if (missing.Count > 0) log.Line($"plex: logos: {missing.Count} title(s) without one; no TMDB key to ask with");
            return;
        }
        int found = 0, none = 0;
        foreach (var item in missing)
        {
            if (ct.IsCancellationRequested) break;
            RemoteExtras? extras;
            try
            {
                extras = item.Type == "show"
                    ? await tmdb.GetShowExtrasAsync(item.TmdbId!.Value, ct).ConfigureAwait(false)
                    : await tmdb.GetFilmExtrasAsync(item.TmdbId!.Value, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is MetadataUnavailableException or HttpRequestException or TaskCanceledException or JsonException)
            {
                // Offline or TMDB busy: asked again next time the server is read.
                log.Warn($"plex: logos: TMDB did not answer for {item.Title} ({ex.Message}); asked again later");
                break;
            }
            if (extras is null) continue; // no answer: not kept, asked again later
            lock (_gate) _known[Key(item)] = extras.LogoUrl ?? "";
            if (string.IsNullOrEmpty(extras.LogoUrl)) none++; else found++;
            // The file is kept as they come, but the screen hears once, at the end: telling it every
            // ten titles rebuilt Home's rows 113 times in 74 s on the first run of rc.49 (1,256
            // titles), and the owner saw Home flash and jump as if pressed (TV, 2026-12-14).
            if ((found + none) % 50 == 0) Save();
        }
        if (found + none > 0) Publish();
        log.Line($"plex: logos: asked TMDB for {found + none} title(s): {found} with a logo, {none} without");
    }

    private int _version;

    /// <summary>Goes up as logos arrive: a library built before then builds again.</summary>
    public int Version => Volatile.Read(ref _version);

    private void Publish()
    {
        Save();
        Interlocked.Increment(ref _version);
        Changed?.Invoke();
    }

    private static Dictionary<string, string> Read(string? file)
    {
        try
        {
            if (file is not null && System.IO.File.Exists(file))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(System.IO.File.ReadAllText(file)) ?? [];
        }
        catch (Exception ex) when (ex is System.IO.IOException or JsonException or UnauthorizedAccessException) { }
        return [];
    }

    private void Save()
    {
        if (_file is null) return;
        try
        {
            string json;
            lock (_gate) json = JsonSerializer.Serialize(_known);
            if (System.IO.Path.GetDirectoryName(_file) is { Length: > 0 } dir) System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(_file + ".new", json);
            System.IO.File.Move(_file + ".new", _file, overwrite: true);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
    }
}

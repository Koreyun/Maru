using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Media.Metadata;

/// <summary>
/// IMDb's scores for the titles in the library, from the list IMDb publishes once a day for
/// personal, non-commercial use (title.ratings.tsv.gz: every title's id, score and votes; about
/// 9 MB, no key). The list is kept in this PC's cache and only read for the ids the library has;
/// the scores found are kept beside it, so a start needs neither the network nor the list.
/// Nothing is fetched while the library has no title with an IMDb id.
/// </summary>
public sealed class ImdbScores
{
    public static readonly Uri ListAddress = new("https://datasets.imdbws.com/title.ratings.tsv.gz");

    /// <summary>How old the list may get before IMDb is asked for a newer one, and the wait after a failed try.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromDays(1), RetryAfter = TimeSpan.FromHours(1);

    private readonly string? _folder;
    private readonly HttpClient? _http;
    private readonly ILogger _log;
    private readonly Func<bool> _enabled;
    private readonly Func<DateTime> _now;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly object _gate = new();
    private Dictionary<string, double?> _scores = new(StringComparer.Ordinal);
    private string? _etag;
    private DateTime _checkedUtc, _notBeforeUtc;
    private int _version;

    /// <param name="folder">Where the list and the scores are kept; null: nothing is kept or fetched.</param>
    /// <param name="http">What fetches the list; null: never fetched.</param>
    /// <param name="enabled">The UseImdbRatings setting, read before each fetch.</param>
    public ImdbScores(string? folder, HttpClient? http, ILogger log, Func<bool>? enabled = null, Func<DateTime>? utcNow = null)
    {
        _folder = folder;
        _http = http;
        _log = log;
        _enabled = enabled ?? (() => true);
        _now = utcNow ?? (() => DateTime.UtcNow);
        Load();
    }

    /// <summary>The shell's, shared by the media folders and every Plex server. Until the shell makes it, one that knows nothing.</summary>
    public static ImdbScores Shared { get; set; } = new(null, null, Serilog.Core.Logger.None);

    /// <summary>Scores arrived or changed (from any thread); once per fetch, however many.</summary>
    public event Action? Changed;

    /// <summary>Goes up with <see cref="Changed"/>: a library built before then builds again.</summary>
    public int Version => Volatile.Read(ref _version);

    /// <summary>"tt0078748" as IMDb writes ids, or null for anything else.</summary>
    public static string? ValidId(string? id)
    {
        id = id?.Trim().ToLowerInvariant();
        return id is { Length: > 2 } && id.StartsWith("tt", StringComparison.Ordinal) && id.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0 ? id : null;
    }

    /// <summary>The title's score out of 10, or null when IMDb has none (or it is not known yet).</summary>
    public double? Get(string? imdbId)
    {
        if (imdbId is null) return null;
        lock (_gate) return _scores.GetValueOrDefault(imdbId);
    }

    /// <summary>Those of <paramref name="ids"/> already looked up, with their score (null: not on IMDb's list).</summary>
    public IReadOnlyDictionary<string, double?> Known(IEnumerable<string> ids)
    {
        var known = new Dictionary<string, double?>(StringComparer.Ordinal);
        lock (_gate)
            foreach (string id in ids)
                if (_scores.TryGetValue(id, out var score)) known[id] = score;
        return known;
    }

    /// <summary>
    /// Looks up the titles not known yet, and all of them again when IMDb has a newer list. Runs
    /// on a worker, one at a time; never throws for a network or disk problem (the scores stay as
    /// they were). True when any score changed.
    /// </summary>
    public Task<bool> FetchAsync(IEnumerable<string?> ids, CancellationToken ct = default)
    {
        if (_folder is null || _http is null) return Task.FromResult(false);
        var wanted = ids.Select(ValidId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return wanted.Count == 0 ? Task.FromResult(false) : Task.Run(() => Fetch(_folder, _http, wanted, ct), CancellationToken.None);
    }

    private async Task<bool> Fetch(string folder, HttpClient http, HashSet<string> wanted, CancellationToken ct)
    {
        bool changed = false;
        try
        {
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                string list = Path.Combine(folder, "title.ratings.tsv.gz"), part = list + ".part";
                var all = new HashSet<string>(wanted, StringComparer.Ordinal);
                lock (_gate) all.UnionWith(_scores.Keys);
                try
                {
                    if (await Download(http, list, part, ct).ConfigureAwait(false) is { } etag)
                    {
                        // Read before it replaces the one kept: a damaged download changes nothing.
                        changed = Keep(Read(part, all));
                        File.Move(part, list, overwrite: true);
                        _etag = etag;
                        _checkedUtc = _now();
                        Save();
                        return changed;
                    }
                }
                catch (Exception ex) when (Expected(ex, ct))
                {
                    _notBeforeUtc = _now() + RetryAfter;
                    _log.Warn($"imdb: the list could not be fetched ({ex.Message}); the scores stay as they are, asked again later");
                }

                lock (_gate) wanted.RemoveWhere(_scores.ContainsKey);
                if (wanted.Count > 0 && File.Exists(list))
                {
                    changed = Keep(Read(list, wanted));
                    Save();
                }
            }
            finally
            {
                _one.Release();
                if (changed)
                {
                    Interlocked.Increment(ref _version);
                    Changed?.Invoke();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (Expected(ex, ct))
        {
            // The list kept here cannot be read: forgotten, so the next look fetches a whole one.
            _etag = null;
            _checkedUtc = default;
            _log.Warn($"imdb: the list kept here could not be read ({ex.Message}); fetched again later");
            // Kept too: otherwise the next start trusts the damaged list again, and asks IMDb only "is there a newer one".
            try { Save(); }
            catch (Exception save) when (save is IOException or UnauthorizedAccessException) { _log.Warn($"imdb: {save.Message}"); }
        }
        return changed;
    }

    private static bool Expected(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
        || (ex is OperationCanceledException && !ct.IsCancellationRequested); // a timeout

    /// <summary>Fetches a newer list into <paramref name="part"/> and returns its tag ("" when IMDb gave none); null when the one kept is still good.</summary>
    private async Task<string?> Download(HttpClient http, string list, string part, CancellationToken ct)
    {
        bool have = File.Exists(list);
        // A check "in the future" (the PC's clock was wrong then) counts as old, or no newer list came until that day.
        var age = _now() - _checkedUtc;
        if (!_enabled() || _now() < _notBeforeUtc || (have && age >= TimeSpan.Zero && age < RefreshAfter)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, ListAddress);
        if (have && !string.IsNullOrEmpty(_etag)) request.Headers.TryAddWithoutValidation("If-None-Match", _etag);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            _checkedUtc = _now();
            Save();
            _log.Line("imdb: the list kept here is IMDb's newest");
            return null;
        }
        response.EnsureSuccessStatusCode();
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        await using (var file = File.Create(part)) await response.Content.CopyToAsync(file, ct).ConfigureAwait(false);
        return response.Headers.ETag?.ToString() ?? "";
    }

    /// <summary>The scores of <paramref name="ids"/> in a list on disk; null for an id that is not in it.</summary>
    private Dictionary<string, double?> Read(string path, HashSet<string> ids)
    {
        var found = ids.ToDictionary(id => id, _ => (double?)null, StringComparer.Ordinal);
        var byId = found.GetAlternateLookup<ReadOnlySpan<char>>();
        int scored = 0;
        using var reader = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        if (reader.ReadLine() is not { } header || !header.StartsWith("tconst\taverageRating\t", StringComparison.Ordinal))
            throw new InvalidDataException("it is not IMDb's list of scores");
        while (reader.ReadLine() is { } line)
        {
            int id = line.IndexOf('\t');
            if (id < 0 || !byId.ContainsKey(line.AsSpan(0, id))) continue;
            var rest = line.AsSpan(id + 1);
            int end = rest.IndexOf('\t');
            if (!double.TryParse(end < 0 ? rest : rest[..end], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double score) || score is <= 0 or > 10) continue;
            byId[line.AsSpan(0, id)] = score;
            scored++;
        }
        _log.Line($"imdb: looked up {ids.Count} title(s): {scored} with a score");
        return found;
    }

    /// <summary>Takes in what a look found; true when a score on screen would differ.</summary>
    private bool Keep(Dictionary<string, double?> found)
    {
        lock (_gate)
        {
            bool changed = found.Any(f => _scores.GetValueOrDefault(f.Key) != f.Value);
            var next = new Dictionary<string, double?>(_scores, StringComparer.Ordinal);
            foreach (var (id, score) in found) next[id] = score;
            _scores = next;
            return changed;
        }
    }

    // ---- kept between starts ----

    private sealed record Kept(string? ETag, DateTime CheckedUtc, Dictionary<string, double?> Scores);

    private string? KeptFile => _folder is null ? null : Path.Combine(_folder, "scores.json");

    private void Load()
    {
        if (KeptFile is not { } file) return;
        try
        {
            if (!File.Exists(file) || JsonSerializer.Deserialize<Kept>(File.ReadAllText(file)) is not { Scores: not null } kept) return;
            _scores = new Dictionary<string, double?>(kept.Scores, StringComparer.Ordinal);
            _etag = kept.ETag;
            _checkedUtc = kept.CheckedUtc;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _log.Warn($"imdb: the scores kept here could not be read ({ex.Message}); looked up again");
        }
    }

    private void Save()
    {
        if (KeptFile is not { } file) return;
        string json;
        lock (_gate) json = JsonSerializer.Serialize(new Kept(_etag, _checkedUtc, _scores));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".new", json);
        File.Move(file + ".new", file, overwrite: true);
    }
}

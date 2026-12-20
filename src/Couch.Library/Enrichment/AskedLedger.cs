using System.Globalization;
using System.Text.Json;
using Couch.Core.Logging;
using Couch.Library.Games;
using Serilog;

namespace Couch.Library.Enrichment;

/// <summary>
/// Which provider was asked about which game, when, and what the game still lacked after the
/// answer: the negative cache. Some details exist nowhere (no service has an age rating for
/// Deadlock, Lossless Scaling or Wallpaper Engine; Fortnite has no Steam store page), so a game
/// can need work forever. Without this every automatic look ran such games through every
/// provider again and downloaded their unfetchable images again. A provider is skipped for a
/// game while an answer is younger than that provider's lifetime (the same as its answers'
/// disk cache) and everything the game lacks now was already lacking then; a game that lacks
/// something new (a picture removed, a library started over) is asked again. Only conclusive
/// answers are written down: never one that was refused, unreachable, failed or held back by
/// the request cap. Kept in &lt;data&gt;\cache\asked.json: provider names, game ids and names,
/// times and field names only.
/// </summary>
public sealed class AskedLedger
{
    private sealed record Entry(DateTime AskedUtc, string[] Lacking);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<DateTime> _now;
    private readonly ILogger _log;
    private readonly string? _path;
    private bool _dirty;

    /// <summary>Entries are dropped from the file once older than this (the longest lifetime).</summary>
    public static readonly TimeSpan KeepAtMost = TimeSpan.FromDays(30);

    /// <param name="path">The file (null: memory only, e.g. a one-off command or a test).</param>
    public AskedLedger(string? path, ILogger log, Func<DateTime>? utcNow = null)
    {
        _path = path;
        _log = log;
        _now = utcNow ?? (() => DateTime.UtcNow);
        Load();
    }

    public static string DefaultPath(Couch.Core.IO.IAppPaths paths) => Path.Combine(paths.DataDirectory, "cache", "asked.json");

    /// <summary>What a game lacks that any provider may give (see <see cref="LibraryEnricher.NeedsWork"/>).</summary>
    public static string[] Lacking(Game g)
    {
        var list = new List<string>(6);
        if (g.Artwork.Cover is null) list.Add("cover");
        if (g.Artwork.Hero is null) list.Add("hero");
        if (g.Artwork.Logo is null) list.Add("logo");
        if (g.Info.Description is null) list.Add("synopsis");
        if (g.Info.AgeRating is null) list.Add("age rating");
        if (g.Genres.Count == 0) list.Add("genres");
        if (g.Store == GameStore.Steam && g.Info.Categories is null) list.Add("categories");
        return [.. list];
    }

    /// <summary>The images a game lacks (all SteamGridDB can give).</summary>
    public static string[] LackingArt(Game g) => [.. Lacking(g).Where(f => f is "cover" or "hero" or "logo")];

    private static string Key(string provider, Game g) => provider + "|" + g.Id + "|" + g.Name;

    /// <summary>
    /// <paramref name="provider"/> was asked about this game within <paramref name="lifetime"/>
    /// and everything in <paramref name="lacking"/> was still missing after its answer.
    /// </summary>
    public bool AlreadyAsked(string provider, Game g, IReadOnlyCollection<string> lacking, TimeSpan lifetime)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(Key(provider, g), out var e)) return false;
            var age = _now() - e.AskedUtc;
            return age >= TimeSpan.Zero && age < lifetime && lacking.All(f => e.Lacking.Contains(f, StringComparer.Ordinal));
        }
    }

    /// <summary>Writes down a conclusive answer: <paramref name="stillLacking"/> is what the game lacked after it.</summary>
    public void Record(string provider, Game g, IReadOnlyCollection<string> stillLacking)
    {
        lock (_gate)
        {
            _entries[Key(provider, g)] = new Entry(_now(), [.. stillLacking]);
            _dirty = true;
        }
    }

    public int Count { get { lock (_gate) return _entries.Count; } }

    /// <summary>Keeps the entries on disk (only when they changed), dropping those past <see cref="KeepAtMost"/>.</summary>
    public void Save()
    {
        if (_path is null) return;
        lock (_gate)
        {
            var cutoff = _now() - KeepAtMost;
            foreach (var old in _entries.Where(e => e.Value.AskedUtc < cutoff).Select(e => e.Key).ToList())
            {
                _entries.Remove(old);
                _dirty = true;
            }
            if (!_dirty) return;
            try
            {
                if (Path.GetDirectoryName(_path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                var file = _entries.ToDictionary(e => e.Key, e => new FileEntry(e.Value.AskedUtc.ToString("O", CultureInfo.InvariantCulture), e.Value.Lacking));
                string temp = _path + ".new";
                File.WriteAllText(temp, JsonSerializer.Serialize(file));
                File.Move(temp, _path, overwrite: true);
                _dirty = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warn($"library: online details: what was asked could not be kept ({ex.GetType().Name}); the next look may ask again");
            }
        }
    }

    private sealed record FileEntry(string Asked, string[] Lacking);

    private void Load()
    {
        if (_path is null || !File.Exists(_path)) return;
        try
        {
            var file = JsonSerializer.Deserialize<Dictionary<string, FileEntry>>(File.ReadAllText(_path)) ?? [];
            foreach (var (key, e) in file)
                if (e?.Asked is not null && DateTime.TryParse(e.Asked, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t))
                    _entries[key] = new Entry(t.ToUniversalTime(), e.Lacking ?? []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Warn($"library: online details: the record of what was asked could not be read ({ex.GetType().Name}); every game is asked again");
        }
    }
}

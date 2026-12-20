using System.Text.Json;
using Couch.Core.IO;

namespace Couch.Core.Browse;

/// <summary>
/// Remembers how each grid was last sorted and filtered (the games grid, films, shows), so a
/// grid opens the way it was left, also after a restart, and Search's recent searches. One small JSON file,
/// %LOCALAPPDATA%\Maru\views.json, of view name to its encoded choice. It holds nothing that
/// matters: a missing, unreadable or newer file just means the defaults, and a write that
/// fails is ignored (the choice still holds while Maru runs).
/// </summary>
public sealed class ViewMemory
{
    public const string FileName = "views.json";

    private readonly IFileSystem? _files;
    private readonly string? _path;
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private bool _loaded;

    /// <param name="files">Null: in memory only (screenshots, tests that need no file).</param>
    public ViewMemory(IFileSystem? files, string? path)
    {
        _files = files;
        _path = path;
    }

    /// <summary>A memory that is never written (screenshots and capture modes).</summary>
    public static ViewMemory InMemory() => new(null, null);

    public static string DefaultPath(IAppPaths paths) => Path.Combine(paths.DataDirectory, FileName);

    public string? Get(string view)
    {
        Load();
        return _values.GetValueOrDefault(view);
    }

    public void Set(string view, string value)
    {
        Load();
        if (_values.TryGetValue(view, out var old) && old == value) return;
        _values[view] = value;
        if (_files is null || _path is null) return;
        try
        {
            if (Path.GetDirectoryName(_path) is { Length: > 0 } dir) _files.CreateDirectory(dir);
            _files.WriteAllText(_path, JsonSerializer.Serialize(_values, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Where Search keeps its recent searches (one entry of views.json, a JSON list).</summary>
    public const string RecentSearchesKey = "search.recent";

    /// <summary>The most recent searches kept: a short row of chips, newest first.</summary>
    public const int MaxRecentSearches = 8;

    /// <summary>The recent searches, newest first (none when the entry is missing or unreadable).</summary>
    public IReadOnlyList<string> RecentSearches()
    {
        if (Get(RecentSearchesKey) is not { Length: > 0 } json) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json) is { } list ? [.. list.Where(q => !string.IsNullOrWhiteSpace(q)).Take(MaxRecentSearches)] : []; }
        catch (JsonException) { return []; }
    }

    /// <summary>
    /// Remembers a search: trimmed, first in the list, an older copy of it (any case) taken out,
    /// at most <see cref="MaxRecentSearches"/> kept. Blank searches are not kept.
    /// </summary>
    public void RememberSearch(string query) =>
        Set(RecentSearchesKey, JsonSerializer.Serialize(WithSearch(RecentSearches(), query)));

    /// <summary>Forgets every recent search.</summary>
    public void ClearRecentSearches() => Set(RecentSearchesKey, "[]");

    /// <summary>The rule for <see cref="RememberSearch"/> on its own (tests).</summary>
    public static IReadOnlyList<string> WithSearch(IReadOnlyList<string> recent, string query)
    {
        string q = query.Trim();
        if (q.Length == 0) return recent;
        return [q, .. recent.Where(r => !string.Equals(r.Trim(), q, StringComparison.OrdinalIgnoreCase)).Take(MaxRecentSearches - 1)];
    }

    private void Load()
    {
        if (_loaded) return;
        _loaded = true;
        if (_files is null || _path is null) return;
        try
        {
            if (!_files.FileExists(_path)) return;
            var read = JsonSerializer.Deserialize<Dictionary<string, string>>(_files.ReadAllText(_path));
            if (read is null) return;
            foreach (var (k, v) in read) _values[k] = v;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }
}

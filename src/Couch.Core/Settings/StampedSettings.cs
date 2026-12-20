namespace Couch.Core.Settings;

/// <summary>
/// Settings read again only when settings.json changed (its write time and size,
/// <paramref name="stamp"/>), so a caller that asks every few seconds (the trickplay maker before
/// each look, the player's options) costs one file stamp instead of a read and a parse each time.
/// With no settings.json (a null stamp) every ask loads, as before: the first load may import the
/// prototype's settings into a new file. Safe from any thread; the settings returned are shared,
/// so callers only read them (CouchSettings is init-only). <paramref name="load"/> gives null when
/// the file could not be opened just now: the last settings stay, and the next ask tries again.
/// </summary>
public sealed class StampedSettings(Func<(DateTime WriteUtc, long Length)?> stamp, Func<CouchSettings?> load)
{
    private readonly object _gate = new();
    private (DateTime, long)? _seen;
    private CouchSettings? _settings;

    /// <summary>How many times the file was actually read (tests check the cache works).</summary>
    public long Loads { get; private set; }

    /// <summary>Maru's own settings.json.</summary>
    public static StampedSettings Of(IO.IFileSystem files, IO.IAppPaths paths) =>
        new(() => FileStamp(paths.SettingsFile), () => new SettingsLoader(files, paths).Load() is { ReadFailed: false } read ? read.Settings : null);

    public CouchSettings Get()
    {
        var now = stamp();
        lock (_gate)
        {
            if (now is not null && _settings is not null && _seen == now.Value) return _settings;
            Loads++;
            // Kept as read, the defaults would stand for the person's settings until the next save.
            if (load() is not { } fresh) return _settings ?? new CouchSettings();
            _settings = fresh;
            _seen = now;
            return _settings;
        }
    }

    /// <summary>The stamp of a file on disk: its write time and size, or null when it does not exist.</summary>
    public static (DateTime WriteUtc, long Length)? FileStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
}

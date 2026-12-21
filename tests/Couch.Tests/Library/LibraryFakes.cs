using System.Text.Json;
using Couch.Library.Import;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Couch.Tests.Library;

/// <summary>Sample files from TestData\Library.</summary>
public static class Samples
{
    public static string Dir => Path.Combine(AppContext.BaseDirectory, "TestData", "Library");
    public static string Text(string relative) => File.ReadAllText(Path.Combine(Dir, relative));
}

/// <summary>An in-memory disk: files by path (any case, either slash); folders exist when something is in them.</summary>
public sealed class FakeLibraryFiles : ILibraryFiles
{
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _bytes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);

    private static string N(string p) => p.Replace('/', '\\').TrimEnd('\\');

    public FakeLibraryFiles Add(string path, string text = "")
    {
        path = N(path);
        _files[path] = text;
        AddDir(Path.GetDirectoryName(path)!);
        return this;
    }

    public FakeLibraryFiles AddBytes(string path, byte[] bytes)
    {
        Add(path);
        _bytes[N(path)] = bytes;
        return this;
    }

    public FakeLibraryFiles AddDir(string path)
    {
        for (string? d = N(path); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d)) _dirs.Add(N(d));
        return this;
    }

    public List<string> Reads { get; } = [];

    public bool FileExists(string path) => _files.ContainsKey(N(path));
    public bool DirectoryExists(string path) => _dirs.Contains(N(path));

    /// <summary>Files another program holds: reading them fails.</summary>
    public HashSet<string> Held { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string ReadAllText(string path)
    {
        Reads.Add(N(path));
        if (Held.Contains(N(path))) throw new IOException("held by another program");
        return _files.TryGetValue(N(path), out var t) ? t : throw new FileNotFoundException(path);
    }

    public byte[] ReadAllBytes(string path)
    {
        Reads.Add(N(path));
        if (_bytes.TryGetValue(N(path), out var b)) return b;
        return _files.TryGetValue(N(path), out var t) ? System.Text.Encoding.UTF8.GetBytes(t) : throw new FileNotFoundException(path);
    }

    /// <summary>Folders that are there but cannot be listed just now (access refused): they list as empty.</summary>
    public HashSet<string> Unlistable { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool CanList(string directory) => !Unlistable.Contains(N(directory));

    public IReadOnlyList<string> Files(string directory, string pattern)
    {
        string dir = N(directory);
        if (Unlistable.Contains(dir)) return [];
        var regex = new System.Text.RegularExpressions.Regex(
            "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return [.. _files.Keys.Where(f => string.Equals(Path.GetDirectoryName(f), dir, StringComparison.OrdinalIgnoreCase) && regex.IsMatch(Path.GetFileName(f)))];
    }

    public IReadOnlyList<string> Directories(string directory)
    {
        string dir = N(directory);
        if (Unlistable.Contains(dir)) return [];
        return [.. _dirs.Where(d => string.Equals(Path.GetDirectoryName(d), dir, StringComparison.OrdinalIgnoreCase))];
    }
}

public sealed class FakeRegistry : IRegistryReader
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);

    private static string K(RegistryHive hive, string key) => hive + "\\" + key.TrimEnd('\\');

    public FakeRegistry Set(RegistryHive hive, string key, string name, string value)
    {
        _values[K(hive, key) + "|" + name] = value;
        return AddKey(hive, key);
    }

    public FakeRegistry AddKey(RegistryHive hive, string key)
    {
        string k = key.TrimEnd('\\');
        while (true)
        {
            _keys.Add(K(hive, k));
            int cut = k.LastIndexOf('\\');
            if (cut < 0) break;
            k = k[..cut];
        }
        return this;
    }

    /// <summary>Loads { "subkey": { "name": "value" } } under a key (TestData\Library\Gog\registry.json).</summary>
    public FakeRegistry LoadJson(RegistryHive hive, string key, string json)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var sub in doc.RootElement.EnumerateObject())
        {
            if (sub.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var v in sub.Value.EnumerateObject()) Set(hive, key + "\\" + sub.Name, v.Name, v.Value.GetString() ?? "");
        }
        return this;
    }

    public string? GetValue(RegistryHive hive, string key, string name) => _values.TryGetValue(K(hive, key) + "|" + name, out var v) ? v : null;

    public IReadOnlyList<string> SubKeys(RegistryHive hive, string key)
    {
        string prefix = K(hive, key) + "\\";
        return [.. _keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !k[prefix.Length..].Contains('\\')).Select(k => k[prefix.Length..])];
    }
}

/// <summary>A Serilog logger that keeps the rendered lines.</summary>
public sealed class LogLines : ILogEventSink
{
    public List<string> Lines { get; } = [];
    public ILogger Logger { get; }

    public LogLines() => Logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(this).CreateLogger();

    public void Emit(LogEvent logEvent) => Lines.Add(logEvent.RenderMessage());

    public bool Any(string part) => Lines.Any(l => l.Contains(part, StringComparison.Ordinal));
}

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Couch.Core.IO;
using Couch.Core.Settings;

namespace Couch.Core.Support;

/// <summary>A file that might go into the bundle.</summary>
public sealed record LogCandidate(string Path, DateTime LastWriteUtc, long Length);

/// <summary>What the bundle needs from the disk. Reads only; the real one opens logs that are still being written.</summary>
public interface ILogBundleSource
{
    /// <summary>The files directly in this folder (none if it does not exist).</summary>
    IReadOnlyList<LogCandidate> ListFiles(string directory);

    bool FileExists(string path);

    /// <summary>The whole file as text, even while another program has it open for writing.</summary>
    string ReadText(string path);
}

/// <summary>One file in the zip.</summary>
public sealed record BundleEntry(string Name, string Text);

public sealed record LogBundleResult(IReadOnlyList<BundleEntry> Entries, IReadOnlyList<string> Skipped);

/// <summary>
/// "Send logs": the files someone needs to see what went wrong, gathered into one zip the user
/// hands over themselves. Nothing is ever uploaded. Included: Couch's logs from the last few
/// days, the loading screen's curtain.log, settings.json with addresses and secrets redacted,
/// and the output of the read-only checks. Never included: tv-address.txt, the adb keys, the
/// libraries' databases, or anything outside %LOCALAPPDATA%\Maru.
/// </summary>
public sealed class LogBundle(ILogBundleSource source, IAppPaths paths)
{
    public const int DefaultDays = 7;

    /// <summary>A log bigger than this is cut to its last part (the newest lines).</summary>
    public const int MaxCharsPerFile = 8 * 1024 * 1024;

    /// <summary>
    /// The `maru-agent check ...` commands whose output goes in the bundle. Every one only reads
    ///. "check windows" is left out: it lists window titles.
    /// </summary>
    public static IReadOnlyList<string> ReadOnlyChecks { get; } = ["settings", "displays", "hdr", "audio", "controller", "idle", "tv"];

    private static readonly string[] LogExtensions = [".log", ".txt"];

    /// <summary>The zip's file name, for example "Maru logs 2026-11-15 2130.zip".</summary>
    public static string ZipName(DateTime local) => $"Maru logs {local:yyyy-MM-dd HHmm}.zip";

    /// <summary>Log files written in the last <paramref name="days"/> days, oldest first.</summary>
    public static IReadOnlyList<LogCandidate> SelectLogs(IEnumerable<LogCandidate> files, DateTime nowUtc, int days)
    {
        var since = nowUtc.AddDays(-Math.Max(1, days));
        return files
            .Where(f => LogExtensions.Contains(Path.GetExtension(f.Path), StringComparer.OrdinalIgnoreCase))
            .Where(f => f.LastWriteUtc >= since)
            .OrderBy(f => f.LastWriteUtc)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Everything that goes in the zip, already redacted.</summary>
    public LogBundleResult Collect(DateTime nowUtc, int days, IReadOnlyList<(string Name, string Output)> checks, Redactor redact)
    {
        var entries = new List<BundleEntry>();
        var skipped = new List<string>();

        void Add(string name, string path, Func<string, string> clean)
        {
            try
            {
                string text = source.ReadText(path);
                if (text.Length > MaxCharsPerFile)
                    text = $"[only the last {MaxCharsPerFile} characters of {text.Length}]\n" + text[^MaxCharsPerFile..];
                entries.Add(new BundleEntry(name, clean(text)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add($"{name}: could not be read ({ex.Message})");
            }
        }

        foreach (var log in SelectLogs(source.ListFiles(paths.LogDirectory), nowUtc, days))
            Add("logs/" + Path.GetFileName(log.Path), log.Path, redact.Text);

        foreach (var (name, path) in new[]
        {
            ("curtain.log", Path.Combine(paths.DataDirectory, "curtain.log")),
            ("dry-run/curtain.log", Path.Combine(paths.DataDirectory, "dry-run", "curtain.log")),
        })
        {
            if (source.FileExists(path)) Add(name, path, redact.Text);
        }

        if (source.FileExists(paths.SettingsFile)) Add("settings.json", paths.SettingsFile, redact.SettingsJson);
        else skipped.Add("settings.json: there is none yet (every setting is the default)");

        foreach (var (name, output) in checks)
            entries.Add(new BundleEntry($"checks/{name}.txt", redact.Text(output)));

        entries.Insert(0, new BundleEntry("README.txt", Readme(nowUtc, days, entries, skipped)));
        return new LogBundleResult(entries, skipped);
    }

    private static string Readme(DateTime nowUtc, int days, List<BundleEntry> entries, List<string> skipped)
    {
        var b = new StringBuilder();
        b.AppendLine("Maru logs");
        b.AppendLine($"Made {nowUtc:yyyy-MM-dd HH:mm} UTC. Nothing was uploaded: this file only goes where you send it.");
        b.AppendLine();
        b.AppendLine($"Inside: Maru's logs from the last {days} days, the loading screen's log, settings.json and the");
        b.AppendLine("output of the read-only checks. The TV's address, other network addresses in settings.json,");
        b.AppendLine("anything that looks like a key or password, and your user folder's path are replaced by <...>.");
        b.AppendLine("Not inside: tv-address.txt, the TV keys, keys.dat (your API keys), the game and media databases.");
        b.AppendLine();
        foreach (var e in entries) b.AppendLine("  " + e.Name);
        if (skipped.Count > 0)
        {
            b.AppendLine();
            b.AppendLine("Left out:");
            foreach (var s in skipped) b.AppendLine("  " + s);
        }
        return b.ToString();
    }

    /// <summary>Writes the entries as a zip.</summary>
    public static void WriteZip(Stream output, IEnumerable<BundleEntry> entries)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var e in entries)
        {
            var entry = zip.CreateEntry(e.Name, CompressionLevel.Optimal);
            using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            w.Write(e.Text);
        }
    }
}

/// <summary>
/// Takes private details out of text before it goes in the bundle: the TV's address (with or
/// without its port), the path of the user's own folder (it holds the Windows user name), and
/// in settings.json every network address and every value whose name looks like a secret.
/// </summary>
public sealed partial class Redactor
{
    public const string TvAddressMark = "<tv-address>";
    public const string TvMacMark = "<tv-mac>";
    public const string AddressMark = "<address>";
    public const string SecretMark = "<redacted>";
    public const string ProfileMark = "%USERPROFILE%";

    private readonly string[] _tvAddresses;
    private readonly string _profile;

    private readonly string[] _secrets;
    private readonly string[] _macs;

    /// <param name="secrets">Values that must never appear (the saved API keys); each is replaced by <see cref="SecretMark"/> wherever it occurs.</param>
    /// <param name="otherTvs">Every other TV Maru knows (a paired LG keeps its address elsewhere): the address, and its network card's number, which waking it writes in the log.</param>
    public Redactor(string? tvAddress, string? userProfile, IEnumerable<string?>? secrets = null, IEnumerable<(string Address, string Mac)>? otherTvs = null)
    {
        var others = (otherTvs ?? []).ToArray();
        _macs = others.Select(t => new string(t.Mac.Where(char.IsAsciiHexDigit).ToArray())).Where(m => m.Length == 12).Distinct().ToArray();
        // Short values could match ordinary words; real keys are long.
        _secrets = (secrets ?? []).OfType<string>().Select(x => x.Trim()).Where(x => x.Length >= 8).Distinct().OrderByDescending(x => x.Length).ToArray();
        // The longer form first, so "1.2.3.4:5555" becomes one mark, not a mark and ":5555".
        _tvAddresses = others.Select(t => t.Address).Prepend(tvAddress ?? "").Select(x => x.Trim())
            .SelectMany(a => new[] { a, a.Contains(':') ? a[..a.LastIndexOf(':')] : a })
            .Where(x => x.Length > 0).Distinct().OrderByDescending(x => x.Length).ToArray();
        _profile = (userProfile ?? "").TrimEnd('\\', '/');
    }

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}(?::\d{1,5})?\b")]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"(key|token|secret|password|passwd|credential|session(start|end)action)", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    /// <summary>A name that suggests a secret (only text values are blanked, so on/off switches such as TvAdbUseSdkKey stay).</summary>
    public static bool LooksSecret(string name) => SecretName().IsMatch(name);

    public string Text(string text)
    {
        foreach (var secret in _secrets) text = text.Replace(secret, SecretMark, StringComparison.Ordinal);
        // Whole addresses only: the TV at 192.168.1.5 must not eat part of 192.168.1.50.
        foreach (var a in _tvAddresses)
            text = Regex.Replace(text, @"(?<![\w.])" + Regex.Escape(a) + @"(?![\w])", TvAddressMark, RegexOptions.IgnoreCase);
        foreach (var m in _macs)
            text = Regex.Replace(text, @"(?<!\w)" + string.Join("[:-]?", m.Chunk(2).Select(c => new string(c))) + @"(?!\w)", TvMacMark, RegexOptions.IgnoreCase);
        if (_profile.Length > 3)
        {
            text = text.Replace(_profile, ProfileMark, StringComparison.OrdinalIgnoreCase);
            // JSON writes backslashes twice.
            text = text.Replace(_profile.Replace("\\", "\\\\"), ProfileMark, StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }

    /// <summary>settings.json: secrets by name, every network address, then the TV address and profile path.</summary>
    public string SettingsJson(string json)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException)
        {
            // Not valid JSON (the loader ignores such a file too): redact it as plain text.
            return Ipv4().Replace(Text(json), AddressMark);
        }
        if (root is not null)
        {
            try { Clean(root, ""); }
            catch (ArgumentException)
            {
                // A name written twice (the loader takes it, a later good value winning): JsonObject
                // refuses it on its first read, which failed the whole bundle. Every copy is kept and blanked.
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                root = KeepRepeats(document.RootElement);
                if (root is not null) Clean(root, "");
            }
        }
        return Text(root?.ToJsonString(SettingsLoader.WriteOptions) ?? json);
    }

    /// <summary>The JSON as nodes, with a repeated name kept as "Name (again)" so nothing is dropped from the bundle.</summary>
    private static JsonNode? KeepRepeats(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var o = new JsonObject();
                foreach (var p in element.EnumerateObject())
                {
                    string name = p.Name;
                    while (o.ContainsKey(name)) name += " (again)";
                    o[name] = KeepRepeats(p.Value);
                }
                return o;
            case JsonValueKind.Array:
                return new JsonArray(element.EnumerateArray().Select(KeepRepeats).ToArray());
            default:
                return JsonValue.Create(element.Clone());
        }
    }

    private void Clean(JsonNode node, string name)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToArray())
                {
                    var child = o[key];
                    if (child is JsonValue v && v.GetValueKind() == JsonValueKind.String && LooksSecret(key))
                        o[key] = SecretMark;
                    else if (child is not null) Clean(child, key);
                }
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++)
                {
                    if (a[i] is JsonValue v && v.GetValueKind() == JsonValueKind.String && LooksSecret(name)) a[i] = SecretMark;
                    else if (a[i] is { } child) Clean(child, name);
                }
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                string s = v.GetValue<string>();
                string r = Ipv4().Replace(s, AddressMark);
                if (r != s) node.ReplaceWith(r);
                break;
        }
    }
}

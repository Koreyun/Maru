using System.Text.Json;
using System.Text.Json.Nodes;
using Couch.Core.IO;

namespace Couch.Core.Settings;

public sealed record SettingsWriteResult(bool Saved, bool Changed, int Written, string? BackupFile, string Message);

/// <summary>
/// Writes settings.json for the settings screen and the first-run setup. Only settings that
/// differ from the defaults (and SettingsLoader.AlwaysWritten) are written, in the order CouchSettings declares them,
/// as plain indented JSON (the same format SettingsLoader writes when it imports settings.ps1),
/// so the file stays short and readable. Before the file is replaced, what was there is kept
/// as settings.json.bak. Keys the loader does not know are not carried over: the loader ignores
/// them anyway (with a warning), and the backup still has them.
/// </summary>
public sealed class SettingsWriter(IFileSystem files, IAppPaths paths)
{
    public string BackupFile => paths.SettingsFile + ".bak";

    /// <summary>
    /// Where a settings.json that could not be read is kept when a save replaces it. Unlike the
    /// .bak, the next save does not overwrite it, so what the user wrote by hand survives.
    /// </summary>
    public string UnreadableFile => paths.SettingsFile + ".unreadable";

    /// <summary>The JSON that would be written for these settings.</summary>
    public static string ToJson(CouchSettings settings)
    {
        var root = new JsonObject();
        foreach (var p in SettingsLoader.Properties)
        {
            object? value = p.GetValue(settings);
            object? fallback = p.GetValue(Defaults);
            if (SettingsCatalog.ValuesEqual(value, fallback) && !SettingsLoader.AlwaysWritten.Contains(p.Name)) continue;
            root[p.Name] = JsonSerializer.SerializeToNode(value, p.PropertyType, SettingsLoader.WriteOptions);
        }
        return root.ToJsonString(SettingsLoader.WriteOptions);
    }

    private static readonly CouchSettings Defaults = new();

    private static readonly JsonDocumentOptions ReadOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>As SettingsLoader reads it: a JSON object (comments and trailing commas allowed).</summary>
    private static bool Readable(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, ReadOptions);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    public SettingsWriteResult Save(CouchSettings settings)
    {
        string json = ToJson(settings);
        int written = JsonNode.Parse(json)!.AsObject().Count;
        try
        {
            files.CreateDirectory(paths.DataDirectory);
            string? backup = null;
            if (files.FileExists(paths.SettingsFile))
            {
                string old = files.ReadAllText(paths.SettingsFile);
                if (old == json)
                    return new SettingsWriteResult(true, false, written, null, $"{paths.SettingsFile} already has these settings; not written");
                if (!Readable(old) && !string.IsNullOrWhiteSpace(old))
                {
                    // The loader used all defaults for a file it could not read, so this save
                    // writes defaults over it; the .bak alone is gone after the next change.
                    string keep = UnreadableFile;
                    if (files.FileExists(keep) && files.ReadAllText(keep) != old)
                        keep = $"{UnreadableFile}-{DateTime.Now:yyyyMMdd-HHmmss}";
                    files.WriteAllText(keep, old);
                    backup = keep;
                }
                files.WriteAllText(BackupFile, old);
                backup ??= BackupFile;
            }
            files.WriteAllText(paths.SettingsFile, json);
            return new SettingsWriteResult(true, true, written, backup,
                $"wrote {paths.SettingsFile}: {written} setting(s) differ from the defaults" + (backup is null ? "" : $"; the previous file is {backup}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SettingsWriteResult(false, false, 0, null, $"could not write {paths.SettingsFile}: {ex.Message}");
        }
    }
}

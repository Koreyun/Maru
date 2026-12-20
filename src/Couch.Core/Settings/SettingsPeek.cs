using System.Text;
using System.Text.Json;

namespace Couch.Core.Settings;

/// <summary>
/// One true-or-false setting read straight from settings.json's text, before the settings are
/// loaded: for the first moments of a start, where loading them all (about 50 ms the first time)
/// would hold up what the setting switches (the shell's early graphics card warm-up,
/// ShellWarmGpuAtStart). Reads as SettingsLoader does: comments and trailing commas are allowed,
/// only the top level counts, names match in any case, a later good value wins, and anything but true or false (or a file
/// that cannot be read) gives the default, which is what the loader keeps for it too.
/// </summary>
public static class SettingsPeek
{
    /// <summary>The setting's value in <paramref name="json"/>, or <paramref name="fallback"/>.</summary>
    public static bool Bool(string? json, string name, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(json)) return fallback;
        bool value = fallback;
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return fallback;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                bool mine = string.Equals(reader.GetString(), name, StringComparison.OrdinalIgnoreCase); // as the loader
                if (!reader.Read()) return fallback;
                if (mine && reader.TokenType is JsonTokenType.True or JsonTokenType.False) value = reader.GetBoolean();
                else reader.Skip();
            }
            // A file that is not whole JSON is not loaded at all: every setting keeps its default.
            if (reader.TokenType != JsonTokenType.EndObject) return fallback;
            return reader.Read() ? fallback : value; // nothing may follow the object
        }
        catch (JsonException) { return fallback; }
    }

    /// <summary>The setting from the settings file at <paramref name="path"/>; <paramref name="fallback"/> when it cannot be read.</summary>
    public static bool Bool(Func<string, string> readAllText, string path, string name, bool fallback)
    {
        try { return Bool(readAllText(path), name, fallback); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return fallback; }
    }
}

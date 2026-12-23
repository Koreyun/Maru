using System.Text.Json;
using System.Text.Json.Nodes;
using Couch.Core.IO;
using Serilog;
using Couch.Core.Logging;

namespace Couch.Core.Session;

/// <summary>
/// What the session remembers between runs: the prototype's state.json, field for field
/// (see Get-State / Save-State). Kept in Couch's own folder, never the prototype's.
/// </summary>
public sealed class CouchState
{
    public bool Couch { get; set; }
    public int SavedTopology { get; set; }
    public string SavedAudioId { get; set; } = "";

    /// <summary>The communications device to put back on leaving (Windows moves it to the TV by itself).</summary>
    public string SavedCommsAudioId { get; set; } = "";

    /// <summary>The last desk sound device seen at the start of a session, kept across sessions.</summary>
    public string LastDeskAudioId { get; set; } = "";

    /// <summary>The last desk communications device seen at the start of a session.</summary>
    public string LastDeskCommsAudioId { get; set; } = "";
    public string RunId { get; set; } = "";
    public long LastRunTicks { get; set; }

    /// <summary>-1 = nothing saved.</summary>
    public int SavedMinAnimate { get; set; } = -1;

    /// <summary>Where the mouse pointer was, "x,y"; "" = not read.</summary>
    public string SavedPointer { get; set; } = "";

    public long CouchSinceTicks { get; set; }

    // ---- a quiet couch (CouchQuiet): what was there before couch mode changed it ----

    /// <summary>The notification switches before couch mode turned them off (SavedValues text); "" = nothing changed, nothing to put back.</summary>
    public string SavedDoNotDisturb { get; set; } = "";

    /// <summary>Windows Update's active hours before couch mode moved them (SavedValues text); "" = nothing changed.</summary>
    public string SavedActiveHours { get; set; } = "";

    /// <summary>Windows' Auto HDR switch before couch mode turned it on (SavedValues text); "" = nothing changed.</summary>
    public string SavedAutoHdr { get; set; } = "";

    // ---- desk safety (RecoveryRule) ----

    /// <summary>
    /// Couch mode is being entered: saved before Enter changes anything and cleared when it has
    /// finished or was rolled back. Still set on a later start = Enter never finished.
    /// </summary>
    public bool Entering { get; set; }

    /// <summary>
    /// The steps of Enter begun so far (EnterStep names, in order), saved as each one starts, so
    /// what a crash in the middle left behind can be undone in reverse order.
    /// </summary>
    public string[] EnterSteps { get; set; } = [];

    /// <summary>The agent process that entered this session (0 = unknown, from before 1.0).</summary>
    public int SessionPid { get; set; }

    /// <summary>When Windows started for that process (a process ID means nothing after a restart).</summary>
    public long SessionBootTicks { get; set; }

    /// <summary>How many times the shell was started again after a crash in this session (ShellRestartsAfterCrash).</summary>
    public int ShellRestarts { get; set; }

    /// <summary>The file was there and could not be read, and no earlier copy is known: these are not its values.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NotRead { get; internal set; }
}

public interface IStateStore
{
    CouchState Load();
    void Save(CouchState state);
}

/// <summary>
/// state.json through IFileSystem. Like Get-State: a missing or unreadable file, or missing
/// fields, mean defaults; fields of the wrong type are skipped. Saving never throws (logged).
/// A file another program holds just now (a backup, a virus scan) is not a missing one: the last
/// state read or saved stands in. Taken as fresh, a couch session passed for the desk, was saved so,
/// and what the desk was like was lost.
/// </summary>
public sealed class JsonStateStore(IFileSystem files, string path, ILogger log) : IStateStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly object _gate = new();
    private string? _last;

    public string FilePath => path;

    public CouchState Load()
    {
        lock (_gate)
        {
            var s = new CouchState();
            if (!files.FileExists(path)) return s;
            string text;
            try { text = files.ReadAllText(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!files.FileExists(path)) return s; // gone between the two looks
                log.Warn($"state: {System.IO.Path.GetFileName(path)} could not be read ({ex.Message}); " + (_last is null ? "no earlier copy" : "using what was last read"));
                if (_last is null) { s.NotRead = true; return s; }
                text = _last;
            }
            try
            {
                if (JsonNode.Parse(text) is not JsonObject o) return s;
                _last = text;
                foreach (var prop in typeof(CouchState).GetProperties())
                {
                    if (!o.TryGetPropertyValue(prop.Name, out var node) || node is null) continue;
                    try
                    {
                        var v = node.Deserialize(prop.PropertyType);
                        if (v is not null) prop.SetValue(s, v);
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { }
                }
            }
            catch (JsonException)
            {
                // Same as the script: an unreadable state file means a fresh state.
            }
            return s;
        }
    }

    public void Save(CouchState state)
    {
        lock (_gate)
        {
            try
            {
                files.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                string text = JsonSerializer.Serialize(state, Options);
                files.WriteAllText(path, text);
                _last = text;
            }
            catch (Exception ex)
            {
                log.Line("could not save state: " + ex.Message);
            }
        }
    }
}

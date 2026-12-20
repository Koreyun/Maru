using Couch.Core.IO;

namespace Couch.Core.Install;

/// <summary>
/// Install and restart chosen on the TV (2026-12-19: "I hate having to go back to my PC every
/// time"). An update is never applied during a couch session (UpdateRules), so the agent leaves couch
/// mode the usual way (the desk exactly as it was), marks it here, and applies it; the tray started
/// on the new version takes the mark and goes back to the TV through TV mode. The mark lasts
/// <see cref="FreshFor"/>: one left behind by an update that never came back never sends a later,
/// ordinary start to the TV.
/// </summary>
public static class CouchAfterUpdate
{
    public const string FileName = "couch-after-update.txt";

    /// <summary>Long enough for a slow update to apply and the tray to start; short enough that a stale mark is not obeyed.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);

    public static string PathIn(string folder) => Path.Combine(folder, FileName);

    /// <summary>Marked just before couch mode is left for the update.</summary>
    public static void Mark(IFileSystem files, string folder, DateTime nowUtc)
    {
        files.CreateDirectory(folder);
        files.WriteAllText(PathIn(folder), nowUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The update did not go ahead: no mark is left.</summary>
    public static void Clear(IFileSystem files, string folder)
    {
        try { if (files.FileExists(PathIn(folder))) files.Delete(PathIn(folder)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// At a start: true when a fresh mark was there (go back to the TV). The mark is gone afterwards
    /// whatever it said, so it is obeyed at most once. Why says what was found, for the log.
    /// </summary>
    public static bool Take(IFileSystem files, string folder, DateTime nowUtc, out string why)
    {
        string path = PathIn(folder);
        if (!files.FileExists(path)) { why = "no update asked to come back to the TV"; return false; }
        string text;
        try { text = files.ReadAllText(path).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { why = "the mark could not be read: " + ex.Message; Clear(files, folder); return false; }
        Clear(files, folder);
        if (!DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at))
        {
            why = $"the mark said \"{text}\", not a time; not obeyed";
            return false;
        }
        var age = nowUtc - at.ToUniversalTime();
        if (age < TimeSpan.Zero || age > FreshFor)
        {
            why = $"the mark is {age.TotalMinutes:0.#} min old (at most {FreshFor.TotalMinutes:0}); not obeyed";
            return false;
        }
        why = $"an update chosen on the TV {age.TotalSeconds:0} s ago";
        return true;
    }
}

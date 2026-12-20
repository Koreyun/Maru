using Couch.Core.Logging;

namespace Couch.Media.Subtitles;

/// <summary>Where a downloaded subtitle went, and why there.</summary>
public sealed record SavedSubtitle(string Path, bool BesideFilm, string? Note);

/// <summary>
/// Where downloaded subtitles are kept. Beside the film as "&lt;film&gt;.&lt;lang&gt;.srt" only when
/// the person allows writing into the films' folders (the SaveSubtitlesNextToFilm setting): the
/// player and other programs find it there by themselves. Otherwise, and whenever the film's
/// folder cannot be written (read-only, a disc, a share without rights), in Maru's own
/// "subtitles\&lt;file-id&gt;" folder, from where the player adds it when the file opens. Nothing
/// beside a film is ever overwritten.
/// </summary>
public sealed class SubtitleFiles(string ownFolder, Serilog.ILogger? log = null)
{
    /// <summary>Maru's own subtitles folder (normally %LOCALAPPDATA%\Maru\subtitles).</summary>
    public string OwnFolder { get; } = ownFolder;

    /// <summary>"subtitles\42": the folder for one library file.</summary>
    public string FolderFor(long fileId) => Path.Combine(OwnFolder, fileId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>"Alien (1979).en.srt" for "Alien (1979).mkv" and "en".</summary>
    public static string NameFor(string videoPath, string language) =>
        Path.GetFileNameWithoutExtension(videoPath) + "." + Safe(language) + ".srt";

    /// <summary>The path the rules give, before anything is written: beside the film when allowed, else the own folder.</summary>
    public string PlannedPath(string videoPath, long fileId, string language, bool besideFilm) =>
        besideFilm && Path.GetDirectoryName(videoPath) is { Length: > 0 } dir
            ? Path.Combine(dir, NameFor(videoPath, language))
            : Path.Combine(FolderFor(fileId), NameFor(videoPath, language));

    /// <summary>
    /// Writes the subtitle by the rules. Beside the film: a free name ("Alien.en.srt", then
    /// "Alien.en.2.srt"; an existing file is never replaced); when that folder cannot be written,
    /// the own folder, with a note saying so. In the own folder the file for that language is
    /// replaced (it is Maru's). Null when it could not be written anywhere.
    /// </summary>
    public SavedSubtitle? Save(string videoPath, long fileId, string language, byte[] content, bool besideFilm)
    {
        string? note = null;
        if (besideFilm && Path.GetDirectoryName(videoPath) is { Length: > 0 } dir)
        {
            string path = FreeName(dir, Path.GetFileNameWithoutExtension(videoPath), Safe(language));
            try
            {
                WriteNew(path, content);
                log?.Line($"subtitles: saved beside the film: {path}");
                return new SavedSubtitle(path, true, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Warn($"subtitles: the film's folder cannot be written ({ex.GetType().Name}: {ex.Message}); keeping it in {OwnFolder}");
                note = $"The film's folder cannot be written to, so {Couch.Core.Brand.AppName} keeps this subtitle in its own folder.";
            }
        }
        try
        {
            string own = Path.Combine(FolderFor(fileId), NameFor(videoPath, language));
            Directory.CreateDirectory(Path.GetDirectoryName(own)!);
            string temp = own + ".new";
            File.WriteAllBytes(temp, content);
            File.Move(temp, own, overwrite: true);
            log?.Line($"subtitles: saved in Maru's folder: {own}");
            return new SavedSubtitle(own, false, note);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Warn($"subtitles: could not be saved anywhere ({ex.GetType().Name}: {ex.Message})");
            return null;
        }
    }

    /// <summary>The subtitles kept in the own folder for a file, oldest first (the player adds them when it opens the file).</summary>
    public IReadOnlyList<string> KeptFor(long fileId)
    {
        try
        {
            string dir = FolderFor(fileId);
            if (!Directory.Exists(dir)) return [];
            return new DirectoryInfo(dir).GetFiles("*.srt").OrderBy(f => f.LastWriteTimeUtc).Select(f => f.FullName).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The numbered ones beside a film ("Alien.en.2.srt", from <see cref="Save"/> when the name was
    /// taken), by number: mpv finds "Alien.en.srt" by itself but not these, so the player adds them.
    /// </summary>
    public IReadOnlyList<string> NumberedBeside(string videoPath)
    {
        try
        {
            if (Path.GetDirectoryName(videoPath) is not { Length: > 0 } dir || !Directory.Exists(dir)) return [];
            string stem = Path.GetFileNameWithoutExtension(videoPath) + ".";
            return new DirectoryInfo(dir).GetFiles("*.srt")
                .Where(f => f.Name.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
                .Select(f => (f.FullName, Parts: Path.GetFileNameWithoutExtension(f.Name)[(stem.Length - 1)..].Split('.')))
                .Where(f => f.Parts.Length == 3 && f.Parts[1].Length is >= 2 and <= 5 && f.Parts[1].All(c => char.IsAsciiLetter(c) || c == '-')
                    && int.TryParse(f.Parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n >= 2)
                .OrderBy(f => int.Parse(f.Parts[2], System.Globalization.CultureInfo.InvariantCulture)).ThenBy(f => f.FullName, StringComparer.OrdinalIgnoreCase)
                .Select(f => f.FullName).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The language a kept file was saved for ("Alien.en.srt" -> "en"), or null.</summary>
    public static string? LanguageOf(string subtitlePath)
    {
        string name = Path.GetFileNameWithoutExtension(subtitlePath);
        int dot = name.LastIndexOf('.');
        if (dot < 0) return null;
        string tail = name[(dot + 1)..];
        // "Alien.en.2.srt": the number is not the language.
        if (tail.All(char.IsDigit) && name[..dot].LastIndexOf('.') is var d2 and >= 0) tail = name[(d2 + 1)..dot];
        return tail.Length is >= 2 and <= 5 ? tail : null;
    }

    private static string FreeName(string dir, string stem, string language)
    {
        string path = Path.Combine(dir, $"{stem}.{language}.srt");
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(dir, $"{stem}.{language}.{n}.srt");
        return path;
    }

    // CreateNew: a file that appeared meanwhile is still never replaced.
    private static void WriteNew(string path, byte[] content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(content);
    }

    private static string Safe(string language) =>
        new string(language.ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray()) is { Length: > 0 } s ? s : "und";
}

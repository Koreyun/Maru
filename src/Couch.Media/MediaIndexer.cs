using Couch.Core.Logging;
using Couch.Media.Data;
using Couch.Media.Parsing;
using Couch.Media.Scanning;
using Serilog;

namespace Couch.Media;

public sealed record IndexResult(ScanResult Scan, int FilmFiles, int EpisodeFiles, int Ignored, int Pruned);

/// <summary>
/// Brings the library in line with the media folders: scan, parse each new file, file it
/// under a film or a show, forget removed files, and drop films and shows with nothing left.
/// One transaction per update, so the Shell never sees half a scan.
/// Ignored files (samples, extras) are recorded without a film or episode, so they are not
/// reported as new on every scan.
/// </summary>
public sealed class MediaIndexer(IMediaFileSystem files, MediaDatabase db, ILogger log, FilenameParser? parser = null, ShareLimits? shares = null)
{
    /// <summary>An episode whose path names no show at all goes here rather than nowhere.</summary>
    public const string UnknownShow = "Unknown show";

    private readonly FilenameParser _parser = parser ?? new FilenameParser();

    /// <summary>
    /// A show in the library with no year whose every file says this one when read now (a year in
    /// square brackets was not read before 2026-12-17) gets it, or the next episode would start a
    /// second show of the same name.
    /// </summary>
    private void TakeYear(string show, int? year, IReadOnlyList<string> roots, IReadOnlySet<string> gone)
    {
        if (year is null || db.FindShow(show, year) is not null || db.FindShow(show, null) is not { } id) return;
        var paths = db.ShowFiles(id).Where(p => !gone.Contains(p)).ToList();
        if (paths.Count == 0 || !paths.All(p => _parser.Parse(p, RootOf(p, roots)) is { Kind: MediaKind.Episode } was && was.Year == year)) return;
        db.SetShowYear(id, year);
        log.Line($"media: {show} is from {year}, as its folder says; kept as one show");
    }

    /// <summary>The folder a show has to itself: the one above a season folder, else the file's own; null for a file loose in a media folder.</summary>
    private static string? ShowFolder(string path, IReadOnlyList<string> roots)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir is not null && FilenameParser.SeasonOf(Path.GetFileName(dir)) is not null) dir = Path.GetDirectoryName(dir);
        return dir is null || RootOf(path, roots) is not { } root || string.Equals(dir.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? null : dir;
    }

    /// <summary>
    /// The show an episode belongs to. Some of a show's files name its year and others do not
    /// ("The.Flash.2014.S01E01", "The.Flash.S02E01"): in one show folder they are one show. Two shows
    /// of one name in folders of their own (the old and the new Battlestar Galactica) stay two.
    /// </summary>
    private long ShowFor(ParsedMedia parsed, string path, IReadOnlyList<string> roots, IReadOnlySet<string> gone)
    {
        string title = parsed.Title.Length > 0 ? parsed.Title : UnknownShow;
        TakeYear(title, parsed.Year, roots, gone);
        if (db.FindShow(title, parsed.Year) is { } exact) return exact;
        // Only a folder called what the show is: two shows of one name can lie together in "Downloads".
        if (ShowFolder(path, roots) is { } folder
            && Metadata.TmdbClient.Normalize(FilenameParser.Clean(Path.GetFileName(folder))).StartsWith(Metadata.TmdbClient.Normalize(title), StringComparison.Ordinal))
        {
            var beside = db.Shows().Where(s => string.Equals(s.Title, title, StringComparison.OrdinalIgnoreCase) && (parsed.Year is null || s.Year is null)
                && db.ShowFiles(s.Id).Any(p => !gone.Contains(p) && string.Equals(ShowFolder(p, roots), folder, StringComparison.OrdinalIgnoreCase))).ToList();
            if (beside.Count == 1)
            {
                if (beside[0].Year is null) db.SetShowYear(beside[0].Id, parsed.Year);
                log.Line($"media: {title}: some of its files name the year {parsed.Year ?? beside[0].Year}, others none; one show, as they share {folder}");
                return beside[0].Id;
            }
        }
        return db.EnsureShow(title, parsed.Year);
    }

    /// <summary>Reads names with what the rest of each folder says (FilenameParser.HoldsSeveralFilms).</summary>
    private Func<string, ParsedMedia> Reader(IEnumerable<string> paths, IReadOnlyList<string> roots)
    {
        var names = paths.ToLookup(p => Path.GetDirectoryName(p) ?? "", p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);
        var shared = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        return path =>
        {
            string dir = Path.GetDirectoryName(path) ?? "";
            if (!shared.TryGetValue(dir, out bool several))
            {
                string folder = Path.GetFileName(dir);
                shared[dir] = several = folder.Length > 0 && _parser.NamesAYear(folder) && _parser.HoldsSeveralFilms(folder, names[dir]);
            }
            return _parser.Parse(path, RootOf(path, roots), several);
        };
    }

    /// <summary>
    /// Files already in the library, read again: all of them once when the rules for names changed
    /// (a name is read only when its file is new, so one read wrongly stayed so for good), and the
    /// films of a folder that got a new file. Films and shows keep their row, with its details,
    /// wherever all its files agree on the new name; what was watched is kept by file.
    /// </summary>
    private int FileAgain(IReadOnlyList<MediaFile> all, Func<string, ParsedMedia> read, IReadOnlyList<string> roots, IReadOnlySet<string> gone, Func<string, bool> wanted, bool shows)
    {
        int changed = 0;
        var films = db.Films().ToDictionary(f => f.Id);
        var mine = all.Where(f => !gone.Contains(f.Path) && RootOf(f.Path, roots) is not null).ToList();
        foreach (var group in mine.Where(f => f.FilmId is not null).GroupBy(f => f.FilmId!.Value))
        {
            if (!films.TryGetValue(group.Key, out var film) || !group.Any(f => wanted(f.Path))) continue;
            bool Same(ParsedMedia p) => p.Kind == MediaKind.Film && string.Equals(p.Title, film.Title, StringComparison.OrdinalIgnoreCase) && p.Year == film.Year;
            var files = group.Select(f => (File: f, Now: read(f.Path))).ToList();
            if (files.All(f => Same(f.Now))) continue;
            var names = files.Select(f => (f.Now.Kind, Title: f.Now.Title.ToUpperInvariant(), f.Now.Year)).Distinct().ToList();
            if (names is [{ Kind: MediaKind.Film }] && db.FindFilm(files[0].Now.Title, files[0].Now.Year) is null)
            {
                db.RenameFilm(film, files[0].Now.Title, files[0].Now.Year);
                changed += files.Count;
                continue;
            }
            if (db.FilmPin(film) is not null) continue; // a person said what it is
            foreach (var (file, now) in files.Where(f => !Same(f.Now)))
            {
                if (now.Kind == MediaKind.Film) db.LinkFilm(file.Id, db.EnsureFilm(now.Title, now.Year), now.Part);
                else if (now.Kind == MediaKind.Episode)
                {
                    db.UnlinkFilm(file.Id);
                    long show = ShowFor(now, file.Path, roots, gone);
                    foreach (int n in now.Episodes) db.LinkEpisodeIfFree(db.EnsureEpisode(show, now.Season!.Value, n, n == now.Episodes[0] ? now.EpisodeTitle : null), file.Id);
                }
                else continue;
                changed++;
            }
        }
        if (!shows) return changed;

        var byPath = mine.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var show in db.Shows())
        {
            var files = db.ShowFiles(show.Id).Where(byPath.ContainsKey).Select(p => (File: byPath[p], Now: read(p))).Where(f => f.Now.Kind == MediaKind.Episode).ToList();
            if (files.Count == 0) continue;
            var names = files.Select(f => (Title: f.Now.Title.ToUpperInvariant(), f.Now.Year)).Distinct().ToList();
            var (title, year) = (files[0].Now.Title, files[0].Now.Year);
            if (names.Count == 1 && title.Length > 0 && !string.Equals(title, show.Title, StringComparison.OrdinalIgnoreCase) && db.FindShow(title, year) is null)
            {
                db.RenameShow(show, title, year);
                changed += files.Count;
            }
            var episodes = db.Episodes(show.Id).Where(e => e.FileId is not null).ToLookup(e => e.FileId!.Value);
            foreach (var (file, now) in files)
            {
                // A number read from something else ("-4K"), and one that was not read ("S01E01.S01E02").
                foreach (var e in episodes[file.Id].Where(e => e.Season == now.Season && !now.Episodes.Contains(e.Number))) { db.UnlinkEpisode(e.Id); changed++; }
                foreach (int n in now.Episodes.Where(n => episodes[file.Id].All(e => e.Season != now.Season || e.Number != n)))
                    if (db.LinkEpisodeIfFree(db.EnsureEpisode(show.Id, now.Season!.Value, n), file.Id)) changed++;
            }
        }
        return changed;
    }

    private static string? RootOf(string path, IReadOnlyList<string> roots) => roots.Where(r => MediaScanner.IsUnder(path, r)).MaxBy(r => r.Length);

    /// <summary>
    /// Files that were renamed or moved: gone from one path and new at another with the same size
    /// and time, and only when no other file of this scan has them too. Taken for a new file, a
    /// renamed film was unwatched and started from the beginning.
    /// </summary>
    private static Dictionary<string, string> Moves(ScanResult scan, IReadOnlyCollection<KnownFile> known)
    {
        var gone = scan.Removed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var was = known.Where(k => k.Size > 0 && gone.Contains(k.Path)).ToLookup(k => (k.Size, k.LastWriteUtc.Ticks));
        return scan.Added.GroupBy(a => (a.Size, a.LastWriteUtc.Ticks))
            .Where(g => g.Count() == 1 && was[g.Key].Count() == 1)
            .ToDictionary(g => g.Single().Path, g => was[g.Key].Single().Path, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The play state is kept by file: an episode that changes to another copy of itself takes
    /// what was watched along, unless that copy has a state of its own.
    /// </summary>
    private void TakeState(PlayState state, long to)
    {
        if (state != PlayState.None && db.GetPlayState(to) == PlayState.None) db.SavePlayState(to, state);
    }

    public IndexResult Update(IReadOnlyCollection<string> folders)
    {
        var roots = folders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(MediaScanner.NormalizeFolder).ToList();
        var known = db.KnownFiles();
        var scan = new MediaScanner(files, log, shares).Scan(roots, known);
        var moves = Moves(scan, known);
        var gone = scan.Removed.Except(moves.Values, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int films = 0, episodes = 0, ignored = 0;

        using var batch = db.BeginBatch();

        var read = Reader(known.Select(k => k.Path).Where(p => !scan.Removed.Contains(p, StringComparer.OrdinalIgnoreCase)).Concat(scan.Added.Select(a => a.Path)), roots);
        int again = 0;
        bool rulesChanged = known.Count > 0 && db.ParsedBy() < FilenameParser.Rules;
        var grown = scan.Added.Select(a => Path.GetDirectoryName(a.Path) ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (known.Count > 0 && (rulesChanged || grown.Count > 0))
        {
            again = FileAgain(db.Files(), read, roots, scan.Removed.ToHashSet(StringComparer.OrdinalIgnoreCase),
                p => rulesChanged || grown.Contains(Path.GetDirectoryName(p) ?? ""), rulesChanged);
            if (rulesChanged) log.Line($"media: names are read by new rules ({FilenameParser.Rules}); {again} file(s) filed again");
        }
        if (db.ParsedBy() != FilenameParser.Rules) db.SetParsedBy(FilenameParser.Rules);

        foreach (var file in scan.Changed)
        {
            db.UpdateFile(file);
            log.Debug("{Line:l}", $"media: ~ {file.Path} (size or time changed)");
        }

        // Moved files first: a new copy of the same episode can then still take their state.
        foreach (var file in scan.Added.OrderBy(f => !moves.ContainsKey(f.Path)))
        {
            var parsed = read(file.Path);
            long fileId;
            bool moved = moves.TryGetValue(file.Path, out string? from);
            if (moved)
            {
                fileId = db.FileByPath(from!)!.Id;
                db.MoveFile(from!, file);
                log.Line($"media: > {from} is now {file.Path}; its resume point and watched state stay");
            }
            else fileId = db.AddFile(file);
            switch (parsed.Kind)
            {
                case MediaKind.Film:
                {
                    long filmId = db.EnsureFilm(parsed.Title, parsed.Year);
                    db.LinkFilm(fileId, filmId, parsed.Part);
                    films++;
                    break;
                }
                case MediaKind.Episode:
                {
                    long showId = ShowFor(parsed, file.Path, roots, gone);
                    for (int i = 0; i < parsed.Episodes.Count; i++)
                    {
                        // A multi-episode file's title belongs to the first episode only.
                        long episodeId = db.EnsureEpisode(showId, parsed.Season!.Value, parsed.Episodes[i], i == 0 ? parsed.EpisodeTitle : null);
                        // A moved file is no newer than before: another copy that has the episode keeps it.
                        if (moved && db.EpisodeFile(episodeId) is { } held && !gone.Contains(db.FileById(held)?.Path ?? "")) continue;
                        if (db.EpisodeFile(episodeId) is { } before) TakeState(db.GetPlayState(before), fileId);
                        db.LinkEpisode(episodeId, fileId);
                    }
                    episodes++;
                    break;
                }
                default:
                    ignored++;
                    break;
            }
            log.Debug("{Line:l}", $"media: + {file.Path} -> {parsed}");
        }

        // After the new files: one that replaces a deleted copy has taken its state by now.
        var left = new Dictionary<long, PlayState>();
        foreach (var path in gone)
        {
            if (db.FileByPath(path) is { } file)
                foreach (long episode in db.EpisodesOfFile(file.Id)) left[episode] = db.GetPlayState(file.Id);
            db.RemoveFile(path);
            log.Line($"media: - {path} (gone; its resume point and watched state are dropped)");
        }

        // A removed file may have been the newer of two copies of an episode: the episode then has
        // no file and was dropped below, while the other copy, never linked and "unchanged", was
        // never looked at again. Unlinked files take back episodes left
        // without one, the newest copy first.
        // The same for an episode another file had only by a name read wrongly.
        if (scan.Removed.Count > 0 || again > 0)
        {
            foreach (var file in db.UnlinkedFiles())
            {
                var parsed = read(file.Path);
                if (parsed.Kind != MediaKind.Episode) continue;
                long showId = ShowFor(parsed, file.Path, roots, gone);
                for (int i = 0; i < parsed.Episodes.Count; i++)
                {
                    long episodeId = db.EnsureEpisode(showId, parsed.Season!.Value, parsed.Episodes[i], i == 0 ? parsed.EpisodeTitle : null);
                    if (!db.LinkEpisodeIfFree(episodeId, file.Id)) continue;
                    if (left.TryGetValue(episodeId, out var state)) TakeState(state, file.Id);
                    log.Line($"media: = {file.Path} is again the file of S{parsed.Season:00}E{parsed.Episodes[i]:00} (the other copy is gone)");
                }
            }
        }

        int pruned = db.PruneEmpty();
        batch.Commit();

        log.Line($"media: library updated: {films} film file(s), {episodes} episode file(s), {ignored} ignored, {pruned} empty entries dropped");
        return new IndexResult(scan, films, episodes, ignored, pruned);
    }
}

/// <summary>Entry points for the agent and the Shell, so neither needs to know the parts.</summary>
public static class MediaScan
{
    /// <summary>Scans <paramref name="folders"/> into the library at <paramref name="databasePath"/>.</summary>
    /// <param name="shares">How long network shares may take (settings ShareTimeoutSeconds, ShareScanTimeoutMinutes); defaults when null.</param>
    public static IndexResult Run(IReadOnlyCollection<string> folders, string databasePath, ILogger log, ShareLimits? shares = null)
    {
        using var db = MediaDatabase.Open(databasePath, log);
        return new MediaIndexer(new PhysicalMediaFileSystem(), db, log, shares: shares).Update(folders);
    }

    /// <summary>
    /// Read-only: what a scan of <paramref name="folder"/> would make of each video file, one
    /// line per file. Writes nothing, so it is safe to run against any folder.
    /// </summary>
    public static IReadOnlyList<string> Preview(string folder, IMediaFileSystem? files = null, FilenameParser? parser = null)
    {
        files ??= new PhysicalMediaFileSystem();
        parser ??= new FilenameParser();
        string root = MediaScanner.NormalizeFolder(folder);
        if (!files.DirectoryExists(root)) return [$"{root}: folder not found"];
        return files.EnumerateFiles(root)
            .Where(f => VideoFiles.IsVideo(f.Path))
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(f => $"{parser.Parse(f.Path, root)}  <-  {Path.GetRelativePath(root, f.Path)}")
            .ToList();
    }
}

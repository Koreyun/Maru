using System.Diagnostics;
using Couch.Core.Logging;
using Couch.Media.Trickplay;
using Serilog;

namespace Couch.Media.Intros;

/// <summary>One episode of a season to look in.</summary>
public sealed record IntroEpisode(long FileId, string Path, int Number);

/// <summary>A season of a show: its episodes with files.</summary>
public sealed record IntroSeason(long ShowId, int Season, string Name, IReadOnlyList<IntroEpisode> Episodes)
{
    public bool Contains(long fileId) => Episodes.Any(e => e.FileId == fileId);
}

public enum IntroOutcome { Done, Waiting, Off, Cancelled, NoPlayer }

/// <summary>A season's run: what it came to, and the episodes whose opening changed (found, moved or gone).</summary>
public sealed record IntroResult(IntroOutcome Outcome, string Why, IReadOnlyList<long> Changed);

/// <summary>
/// Looks for the openings of one season: every episode's sound is read once (<see cref="IntroReader"/>,
/// kept in <see cref="IntroCache"/>), asking the rules before each; then each episode is matched
/// against the rest (<see cref="IntroMatcher"/>), again only when the season's episodes changed.
/// Every finding is logged with how many episodes agreed.
/// </summary>
public sealed class IntroFinder(IntroReader reader, IntroCache cache, ILogger log)
{
    /// <summary>Waits <paramref name="time"/> or until cancelled (tests pass one that returns at once).</summary>
    public Action<TimeSpan, CancellationToken> Sleep { get; init; } = (t, ct) => ct.WaitHandle.WaitOne(t);

    /// <summary>The file's size and last write, or null when it is gone (a fake in tests).</summary>
    public Func<string, (long Bytes, long Ticks)?> Stamp { get; init; } = DefaultStamp;

    public IntroReadOptions Options { get; init; } = new();

    public IntroMatchRules Rules { get; init; } = IntroMatchRules.Default;

    /// <summary>Episodes that could not be read this run of the shell (not tried again until it restarts).</summary>
    private readonly HashSet<long> _unreadable = [];

    /// <summary>True when every episode of the season has a record and its opening was looked for against the season as it is.</summary>
    public bool IsDone(IntroSeason season)
    {
        var records = Records(season);
        // An episode still to read (one that is there and was not given up on) is work left.
        if (season.Episodes.Any(e => !records.ContainsKey(e.FileId) && !_unreadable.Contains(e.FileId) && Stamp(e.Path) is not null)) return false;
        if (records.Count < 2) return true;
        string key = IntroRecord.Key(records.Keys);
        return records.Values.All(r => r.ComparedWith == Others(key, r.FileId));
    }

    /// <summary>An episode's file cannot be reached now (a drive that is off): the season is worth another look later.</summary>
    public bool Missing(IntroSeason season) => season.Episodes.Any(e => !_unreadable.Contains(e.FileId) && Stamp(e.Path) is null);

    public IntroResult Run(IntroSeason season, Func<IntroVerdict> ask, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            int read = 0;
            foreach (var e in season.Episodes)
            {
                if (_unreadable.Contains(e.FileId) || Stamp(e.Path) is not { } stamp || cache.Load(e.FileId, stamp.Bytes, stamp.Ticks) is not null) continue;
                var verdict = ask();
                if (verdict.Go != TrickplayGo.Run)
                {
                    if (read > 0) log.Line($"intros: {season.Name}: stopped after reading {read} episode(s) ({verdict.Why}); it carries on later");
                    return new(verdict.Go == TrickplayGo.Off ? IntroOutcome.Off : IntroOutcome.Waiting, verdict.Why, []);
                }
                ct.ThrowIfCancellationRequested();
                if (reader.Read(e.FileId, e.Path, Options, ask, ct, out var stopped) is not { } reading)
                {
                    if (ReferenceEquals(stopped, IntroReader.NoPlayer)) return new(IntroOutcome.NoPlayer, stopped.Why, []);
                    if (stopped is not null) return new(stopped.Go == TrickplayGo.Off ? IntroOutcome.Off : IntroOutcome.Waiting, stopped.Why, []);
                    _unreadable.Add(e.FileId);
                    continue;
                }
                cache.Save(new IntroRecord
                {
                    FileId = e.FileId, SourcePath = e.Path, SourceBytes = stamp.Bytes, SourceWriteTicks = stamp.Ticks,
                    Prints = IntroRecord.EncodePrints(reading.Prints),
                    MarkedStartSeconds = reading.Marked?.Start.TotalSeconds, MarkedEndSeconds = reading.Marked?.End.TotalSeconds,
                });
                read++;
                if (verdict.Pace > TimeSpan.Zero) Sleep(verdict.Pace, ct);
            }
            var changed = Match(season);
            log.Line($"intros: {season.Name}: done in {watch.Elapsed.TotalSeconds:0.0} s ({read} episode(s) read, {changed.Count} opening(s) changed)");
            return new(IntroOutcome.Done, "done", changed);
        }
        catch (OperationCanceledException)
        {
            log.Line($"intros: {season.Name}: cancelled; it carries on later");
            return new(IntroOutcome.Cancelled, "cancelled", []);
        }
    }

    /// <summary>Matches every episode whose season changed since it was last matched; the episodes whose opening changed.</summary>
    private List<long> Match(IntroSeason season)
    {
        var records = Records(season);
        var changed = new List<long>();
        if (records.Count < 2) return changed;
        string key = IntroRecord.Key(records.Keys);
        var prints = records.Values.Select(r => new IntroPrints(r.FileId, r.DecodePrints(), r.Marked)).ToList();
        foreach (var e in season.Episodes)
        {
            if (!records.TryGetValue(e.FileId, out var record)) continue;
            string others = Others(key, e.FileId);
            if (record.ComparedWith == others) continue;
            var self = prints.First(p => p.FileId == e.FileId);
            var found = IntroMatcher.Find(self, prints.Where(p => p.FileId != e.FileId).ToList(), Rules);
            var updated = record with
            {
                ComparedWith = others,
                FoundStartSeconds = found?.Span.Start.TotalSeconds, FoundEndSeconds = found?.Span.End.TotalSeconds, Agreeing = found?.Agreeing ?? 0,
            };
            cache.Save(updated);
            string marks = record.Marked is { } m ? $"; its own chapters mark {m}, which wins" : "";
            log.Line(found is null
                ? $"intros: {season.Name} E{e.Number} (file {e.FileId}): no opening shared with the other {prints.Count - 1} episode(s){marks}"
                : $"intros: {season.Name} E{e.Number} (file {e.FileId}): opening at {found.Span}, shared with {found.Agreeing} of {found.Compared} other episode(s)" +
                  $"{(found.LinedUpOnChapters ? ", edges from their intro chapters" : "")}{marks}");
            if (record.Found != updated.Found) changed.Add(e.FileId);
        }
        return changed;
    }

    /// <summary>The found opening of a file, if its record is still good; null when none was found or it was never looked for.</summary>
    public IntroSpan? Found(long fileId, string path) =>
        Stamp(path) is { } s && cache.Load(fileId, s.Bytes, s.Ticks) is { } r ? r.Found : null;

    private Dictionary<long, IntroRecord> Records(IntroSeason season)
    {
        var records = new Dictionary<long, IntroRecord>();
        foreach (var e in season.Episodes)
            if (Stamp(e.Path) is { } s && cache.Load(e.FileId, s.Bytes, s.Ticks) is { } r) records[e.FileId] = r;
        return records;
    }

    private static string Others(string key, long fileId) =>
        IntroRecord.Key(key.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).Where(i => i != fileId));

    private static (long, long)? DefaultStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
}

/// <summary>Whether an episode may be read now, the pause after it, and how fast (null: as fast as it decodes).</summary>
public sealed record IntroVerdict(TrickplayGo Go, string Why)
{
    public TimeSpan Pace { get; init; }

    /// <summary>At most this many times real time (the reader pauses mpv when ahead); null: no limit.</summary>
    public double? MaxSpeed { get; init; }
}

/// <summary>When seasons are read (the same rules as the scrub thumbnails).</summary>
public static class IntroSchedule
{
    /// <summary>The pause between two episodes read while a film plays (each takes about a second of one core).</summary>
    public static readonly TimeSpan PaceWhilePlaying = TimeSpan.FromSeconds(2);

    /// <summary>
    /// While a film plays, an episode is read at most this many times faster than real time
    /// (10 minutes in 75 s: about 13 MB/s of a 1080p episode, beside the film's own 2 MB/s).
    /// </summary>
    public const double MaxSpeedWhilePlaying = 8;

    public static IntroVerdict Decide(TrickplayConditions now, bool seasonOfThePlayingEpisode, TrickplayRules? rules = null)
    {
        var r = rules ?? TrickplayRules.Default;
        if (!now.Enabled) return new(TrickplayGo.Off, "the Find intros setting is off");
        if (now.GameRunning) return new(TrickplayGo.Wait, "a game is running");
        if (now.PlayingFileId is not null)
        {
            if (!seasonOfThePlayingEpisode) return new(TrickplayGo.Wait, "a film is playing (only its own season is looked at meanwhile)");
            if (now.PlayerBusy) return new(TrickplayGo.Wait, "the player is busy");
            return new(TrickplayGo.Run, "the season playing, on demand") { Pace = PaceWhilePlaying, MaxSpeed = MaxSpeedWhilePlaying };
        }
        if (now.SinceLastInput < r.IdleAfter) return new(TrickplayGo.Wait, $"in use (idle after {r.IdleAfter.TotalSeconds:0} s without a press)");
        return new(TrickplayGo.Run, "idle") { Pace = r.PaceWhileIdle };
    }
}

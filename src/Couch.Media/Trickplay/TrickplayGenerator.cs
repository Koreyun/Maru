using System.Diagnostics;
using System.Globalization;
using Couch.Core.Logging;
using Couch.Media.Playback.Mpv;
using Serilog;

namespace Couch.Media.Trickplay;

/// <summary>Puts loose thumbnails into one JPEG sprite sheet (the shell's is SkiaSharp; tests write a
/// list).</summary>
public interface ITrickplaySheetWriter
{
    /// <param name="tiles">The frames in order, left to right, top to bottom; a missing one (null or
    /// no file) stays black.</param>
    void Write(IReadOnlyList<string?> tiles, int columns, int tileWidth, int tileHeight, int sheetWidth, int sheetHeight, string path, int jpegQuality);
}

/// <summary>A film to make a strip for.</summary>
public sealed record TrickplayJob(long FileId, string Path, long SourceBytes, long SourceWriteTicks);

/// <summary>How the strips are made (the Trickplay settings, and the thumbnail mpv's named
/// options).</summary>
public sealed record TrickplayOptions
{
    /// <summary>TrickplayIntervalSeconds: one thumbnail every this many seconds.</summary>
    public int IntervalSeconds { get; init; } = 10;

    /// <summary>A thumbnail's width in pixels (DesignTokens.Size.ScrubThumbWidth); the height follows
    /// the picture.</summary>
    public int TileWidth { get; init; } = 320;

    public int Columns { get; init; } = 10;
    public int Rows { get; init; } = 10;
    public int JpegQuality { get; init; } = 80;

    /// <summary>
    /// The filter that tone-maps an HDR (PQ or HLG) film's frames to SDR before they are shrunk, so
    /// its thumbnails are not washed out. A named workaround: empty switches it off (logged), and if
    /// the libmpv build lacks zscale the plain shrink is used and that is logged.
    /// </summary>
    public string HdrToSdrFilter { get; init; } = "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p";

    /// <summary>While the rules say wait, the thumbnail mpv stays open this long before it is closed
    /// (the job carries on later from its last frame).</summary>
    public TimeSpan HoldOpenWhileWaiting { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long one load or seek may take before the thumbnail is given up (and left
    /// black).</summary>
    public TimeSpan StepTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The thumbnail mpv's options: no window, no sound device and nothing heard (ao=null,
    /// mute, volume 0, no sound track decoded), no subtitles, no scripts or config, paused,
    /// keyframe seeks only, software decoding on two threads so the film playing keeps the
    /// graphics card's decoder to itself, and frames written as JPEG.
    /// </summary>
    public static IReadOnlyList<(string Name, string Value)> MpvOptions { get; } =
    [
        ("vo", "null"), ("ao", "null"), ("mute", "yes"), ("volume", "0"), ("aid", "no"), ("sid", "no"),
        ("config", "no"), ("terminal", "no"), ("input-default-bindings", "no"), ("input-vo-keyboard", "no"), ("osc", "no"),
        ("load-scripts", "no"), ("ytdl", "no"), ("sub-auto", "no"), ("audio-file-auto", "no"), ("cache", "no"),
        ("idle", "yes"), ("pause", "yes"), ("keep-open", "always"), ("hr-seek", "no"),
        ("hwdec", "no"), ("vd-lavc-threads", "2"), ("vd-lavc-skiploopfilter", "all"),
        ("screenshot-format", "jpg"), ("screenshot-jpeg-quality", "90"),
    ];
}

/// <summary>How a run ended. NoPlayer: mpv itself could not be started (not installed yet), which says nothing about the film.</summary>
public enum TrickplayOutcome { Done, Waiting, Off, Failed, Cancelled, NoPlayer }

public sealed record TrickplayResult(TrickplayOutcome Outcome, string Why, TrickplayIndex? Index = null)
{
    /// <summary>Thumbnails made in this run (a run that carried on counts only its own).</summary>
    public int Made { get; init; }
}

/// <summary>
/// Makes one film's strip with a second, headless mpv (see <see cref="TrickplayOptions.MpvOptions"/>):
/// the film is loaded paused with a scale filter to the tile size, then for each thumbnail a
/// keyframe seek to the middle of its slot and mpv's screenshot-to-file of the decoded frame (no
/// window: vo=null hands screenshots the last decoded frame). Frames go to the strip's work folder
/// first, so a run cut short (the rules say wait, the shell closes) carries on where it stopped;
/// when all are there they are put into sheets, index.json is written last, and the work folder
/// goes. Before every thumbnail it asks the rules (<paramref name="ask"/>) and sleeps the pace
/// they give. Runs on the caller's thread (the shell's low-priority worker).
/// Chosen over ffmpeg (not shipped with Maru) and over vo=image (which decodes the whole film).
/// </summary>
public sealed class TrickplayGenerator(Func<IMpv> mpvFactory, ITrickplaySheetWriter sheets, TrickplayCache cache, ILogger log)
{
    /// <summary>Waits <paramref name="time"/> or until cancelled (tests pass one that returns at
    /// once).</summary>
    public Action<TimeSpan, CancellationToken> Sleep { get; init; } = (t, ct) => ct.WaitHandle.WaitOne(t);

    public TrickplayResult Generate(TrickplayJob job, TrickplayOptions options, Func<TrickplayVerdict> ask, CancellationToken ct)
    {
        var first = ask();
        if (first.Go != TrickplayGo.Run) return new(first.Go == TrickplayGo.Off ? TrickplayOutcome.Off : TrickplayOutcome.Waiting, first.Why);
        string folder = cache.FolderFor(job.FileId), work = cache.WorkFor(job.FileId);
        var watch = Stopwatch.StartNew();
        IMpv? mpv = null;
        int made = 0;
        try
        {
            Directory.CreateDirectory(work);
            log.Line($"trickplay: making the strip for file {job.FileId} ({job.Path}): one every {options.IntervalSeconds} s, {options.TileWidth} px wide ({first.Why})");
            try { mpv = mpvFactory(); }
            catch (MpvException ex)
            {
                log.Warn($"trickplay: the video player could not be started ({ex.Message}); no strips until it can");
                return new(TrickplayOutcome.NoPlayer, ex.Message);
            }
            foreach (var (name, value) in TrickplayOptions.MpvOptions) mpv.SetOption(name, value);
            mpv.Initialize();
            mpv.Command("loadfile", job.Path, "replace");
            if (WaitFor(mpv, MpvEventId.FileLoaded, options.StepTimeout, ct) is { } loadProblem) return Fail(job, loadProblem);
            // The first frame is decoded paused; its size is known after it.
            WaitFor(mpv, MpvEventId.PlaybackRestart, options.StepTimeout, ct);
            if (!double.TryParse(mpv.GetProperty("duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) || seconds <= 0)
                return Fail(job, "its length is not known");
            int dw = Int(mpv.GetProperty("dwidth")) ?? Int(mpv.GetProperty("width")) ?? 0;
            int dh = Int(mpv.GetProperty("dheight")) ?? Int(mpv.GetProperty("height")) ?? 0;
            var index = new TrickplayIndex
            {
                FileId = job.FileId, SourcePath = job.Path, SourceBytes = job.SourceBytes, SourceWriteTicks = job.SourceWriteTicks,
                DurationSeconds = seconds, IntervalSeconds = Math.Max(1, options.IntervalSeconds),
                TileWidth = options.TileWidth, TileHeight = TrickplayIndex.HeightFor(options.TileWidth, dw, dh),
                Columns = Math.Max(1, options.Columns), Rows = Math.Max(1, options.Rows),
                Count = TrickplayIndex.CountFor(TimeSpan.FromSeconds(seconds), options.IntervalSeconds),
            };
            SetFilter(mpv, job, index, options);
            StartWorkFor(job, index, work);

            for (int i = 0; i < index.Count; i++)
            {
                string tile = TilePath(work, i);
                if (File.Exists(tile)) continue;
                var verdict = ask();
                if (verdict.Go != TrickplayGo.Run)
                {
                    verdict = Hold(verdict, options, ask, ct);
                    if (verdict.Go != TrickplayGo.Run)
                    {
                        log.Line($"trickplay: file {job.FileId} stopped at {i} of {index.Count} ({verdict.Why}); it carries on later");
                        return new(verdict.Go == TrickplayGo.Off ? TrickplayOutcome.Off : TrickplayOutcome.Waiting, verdict.Why) { Made = made };
                    }
                }
                ct.ThrowIfCancellationRequested();
                var at = index.CaptureAt(i);
                mpv.Command("seek", at.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture), "absolute+keyframes");
                if (WaitFor(mpv, MpvEventId.PlaybackRestart, options.StepTimeout, ct) is { } seekProblem)
                {
                    log.Warn($"trickplay: file {job.FileId}: thumbnail {i} at {at:hh\\:mm\\:ss} skipped ({seekProblem}); it stays black");
                    continue;
                }
                try { mpv.Command("screenshot-to-file", tile, "video"); made++; }
                catch (MpvException ex) { log.Warn($"trickplay: file {job.FileId}: thumbnail {i} not written ({ex.Message}); it stays black"); }
                if (verdict.Pace > TimeSpan.Zero) Sleep(verdict.Pace, ct);
            }
            mpv.Dispose();
            mpv = null;

            for (int s = 0; s < index.SheetCount; s++)
            {
                ct.ThrowIfCancellationRequested();
                int from = s * index.PerSheet, n = Math.Min(index.PerSheet, index.Count - from);
                var tiles = Enumerable.Range(from, n).Select(i => TilePath(work, i)).Select(p => File.Exists(p) ? p : null).ToList();
                var (w, h) = index.SheetSize(s);
                sheets.Write(tiles, index.Columns, index.TileWidth, index.TileHeight, w, h, Path.Combine(folder, TrickplayIndex.SheetName(s)), options.JpegQuality);
            }
            index = index with { MadeUtc = DateTime.UtcNow };
            string json = Path.Combine(folder, TrickplayIndex.FileName);
            File.WriteAllText(json + ".tmp", index.ToJson());
            File.Move(json + ".tmp", json, overwrite: true);
            Directory.Delete(work, recursive: true);
            log.Line($"trickplay: file {job.FileId} done: {index.Count} thumbnails of {index.TileWidth} x {index.TileHeight} in {index.SheetCount} sheet(s), {made} made in this run, {watch.Elapsed.TotalSeconds:0.0} s");
            return new(TrickplayOutcome.Done, "made", index) { Made = made };
        }
        catch (OperationCanceledException)
        {
            log.Line($"trickplay: file {job.FileId} cancelled after {made} thumbnail(s); it carries on later");
            return new(TrickplayOutcome.Cancelled, "cancelled") { Made = made };
        }
        catch (Exception ex) when (ex is MpvException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Fail(job, $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            mpv?.Dispose();
        }
    }

    /// <summary>A loose frame's path in the work folder.</summary>
    public static string TilePath(string work, int index) => Path.Combine(work, "t" + index.ToString("00000", CultureInfo.InvariantCulture) + ".jpg");

    /// <summary>The work folder's note of what its loose frames were made from.</summary>
    public const string WorkStampName = "made-from.txt";

    /// <summary>
    /// Loose frames are named by their place alone, so frames left by a run cut short are only
    /// carried on with when they were made from this same file (size, last write) at this interval
    /// and size. A file replaced in place by another encode with the same name, or a new
    /// TrickplayIntervalSeconds, starts again rather than mixing in the old frames. Frames from a
    /// build before the note start again too.
    /// </summary>
    private void StartWorkFor(TrickplayJob job, TrickplayIndex index, string work)
    {
        string stampPath = Path.Combine(work, WorkStampName);
        string stamp = string.Create(CultureInfo.InvariantCulture,
            $"{job.SourceBytes} {job.SourceWriteTicks} every {index.IntervalSeconds} s {index.TileWidth}x{index.TileHeight}");
        string? was = File.Exists(stampPath) ? File.ReadAllText(stampPath) : null;
        if (was != stamp && Directory.EnumerateFiles(work, "t*.jpg").Any())
        {
            log.Line($"trickplay: file {job.FileId}: the frames left from before were made from {(was is null ? "an unknown version" : "\"" + was + "\"")}, not \"{stamp}\"; starting again");
            Directory.Delete(work, recursive: true);
            Directory.CreateDirectory(work);
        }
        if (was != stamp) File.WriteAllText(stampPath, stamp);
    }

    private TrickplayResult Fail(TrickplayJob job, string why)
    {
        log.Warn($"trickplay: no strip for file {job.FileId} ({job.Path}): {why}");
        return new(TrickplayOutcome.Failed, why);
    }

    /// <summary>The shrink to the tile size, after the HDR tone-map for a PQ or HLG film (when that
    /// filter is on and this mpv has it).</summary>
    private void SetFilter(IMpv mpv, TrickplayJob job, TrickplayIndex index, TrickplayOptions options)
    {
        string scale = $"scale={index.TileWidth}:{index.TileHeight}";
        string gamma = mpv.GetProperty("video-params/gamma") ?? "";
        bool hdr = gamma is "pq" or "hlg";
        if (hdr && options.HdrToSdrFilter.Length > 0)
        {
            try
            {
                mpv.SetProperty("vf", $"lavfi=[{options.HdrToSdrFilter},{scale}]");
                log.Line($"trickplay: file {job.FileId} is HDR ({gamma}): its thumbnails are tone-mapped to SDR (TrickplayOptions.HdrToSdrFilter)");
                return;
            }
            catch (MpvException ex) { log.Warn($"trickplay: file {job.FileId}: the HDR tone-map filter was refused ({ex.Message}); plain shrink, the thumbnails may look pale"); }
        }
        else if (hdr) log.Line($"trickplay: file {job.FileId} is HDR ({gamma}) and the tone-map filter is off: plain shrink");
        mpv.SetProperty("vf", $"lavfi=[{scale}]");
    }

    /// <summary>Waits in place while the rules say wait, up to
    /// <see cref="TrickplayOptions.HoldOpenWhileWaiting"/>; the last verdict.</summary>
    private TrickplayVerdict Hold(TrickplayVerdict verdict, TrickplayOptions options, Func<TrickplayVerdict> ask, CancellationToken ct)
    {
        var step = TimeSpan.FromMilliseconds(250);
        for (var waited = TimeSpan.Zero; verdict.Go == TrickplayGo.Wait && waited < options.HoldOpenWhileWaiting; waited += step)
        {
            Sleep(step, ct);
            ct.ThrowIfCancellationRequested();
            verdict = ask();
        }
        return verdict;
    }

    /// <summary>Reads mpv's events until <paramref name="wanted"/>; null when it came, else what went
    /// wrong.</summary>
    private static string? WaitFor(IMpv mpv, MpvEventId wanted, TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            var e = mpv.WaitEvent(0.25);
            if (e.Id == wanted) return null;
            if (e.Id == MpvEventId.EndFile && e.EndReason == MpvEndFileReason.Error) return MpvPlayer.Describe(e.EndError);
            if (e.Id == MpvEventId.Shutdown) return "mpv shut down";
        }
        return $"no {wanted} within {timeout.TotalSeconds:0} s";
    }

    private static int? Int(string? s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0 ? v : null;
}

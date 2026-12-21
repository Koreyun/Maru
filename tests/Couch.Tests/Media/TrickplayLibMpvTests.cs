using Couch.Media.Playback.Mpv;
using Couch.Media.Trickplay;
using Couch.Shell.Pages.Media.Trickplay;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>
/// The real libmpv making a real strip, headless and silent (vo=null, ao=null, mute, volume 0):
/// only on a PC with Maru's libmpv and a clip named by MARU_TRICKPLAY_CLIP (a scratch copy; never
/// a library file). It proves the shinchiro build takes screenshot-to-file with no window after a
/// keyframe seek, with the scale filter applied, and that the sheets and index come out right.
/// </summary>
public sealed class TrickplayLibMpvTests
{
    public const string ClipVariable = "MARU_TRICKPLAY_CLIP";

    [LibMpvFact]
    public void The_installed_libmpv_makes_a_strip_of_a_clip_without_a_window_or_sound()
    {
        string? clip = Environment.GetEnvironmentVariable(ClipVariable);
        if (clip is null || !File.Exists(clip)) return; // nothing to make a strip of on this PC
        var log = new List<string>();
        string root = Path.Combine(Path.GetTempPath(), "maru-trickplay-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new TrickplayCache(root, ListSink.Logger(log));
            var made = new List<IMpv>();
            var generator = new TrickplayGenerator(() => { var m = LibMpv.Create(LibMpvFactAttribute.Path); made.Add(m); return m; },
                new SkiaTrickplaySheetWriter(), cache, ListSink.Logger(log));
            var info = new FileInfo(clip);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = generator.Generate(new TrickplayJob(7, clip, info.Length, info.LastWriteTimeUtc.Ticks), new TrickplayOptions(),
                () => new TrickplayVerdict(TrickplayGo.Run, "test"), CancellationToken.None);
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "maru-trickplay-libmpv.log"), log.Append($"took {watch.Elapsed}"));
            Assert.Equal(TrickplayOutcome.Done, result.Outcome);
            var index = cache.Load(7, info.Length, info.LastWriteTimeUtc.Ticks);
            Assert.NotNull(index);
            Assert.Equal(320, index!.TileWidth);
            Assert.True(result.Made >= index.Count - 1, $"{result.Made} of {index.Count} made");
            Assert.True(File.Exists(Path.Combine(cache.FolderFor(7), TrickplayIndex.SheetName(0))));
            Assert.False(Directory.Exists(cache.WorkFor(7)));
            string? keep = Environment.GetEnvironmentVariable("MARU_TRICKPLAY_KEEP");
            if (keep is { Length: > 0 })
                foreach (var f in Directory.GetFiles(cache.FolderFor(7))) File.Copy(f, Path.Combine(keep, Path.GetFileName(f)), overwrite: true);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}

using Couch.Media.Intros;
using Couch.Media.Playback.Mpv;
using Couch.Media.Trickplay;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>
/// The real libmpv reading the sound of a real season: only on a PC with Maru's libmpv and a
/// folder of episodes named by MARU_INTRO_SEASON (read only; the records go to a scratch folder).
/// It proves the shinchiro build writes ao=pcm faster than real time with no sound heard, and
/// what the finder makes of the season; the findings are written to maru-intros-libmpv.log in
/// the temp folder.
/// </summary>
public sealed class IntroLibMpvTests
{
    public const string SeasonVariable = "MARU_INTRO_SEASON";

    [LibMpvFact]
    public void The_installed_libmpv_reads_a_seasons_sound_and_the_openings_are_found()
    {
        string? folder = Environment.GetEnvironmentVariable(SeasonVariable);
        if (folder is null || !Directory.Exists(folder)) return; // no season to read on this PC
        var log = new List<string>();
        string root = Path.Combine(Path.GetTempPath(), "maru-intros-" + Guid.NewGuid().ToString("N"));
        try
        {
            var reader = new IntroReader(() => LibMpv.Create(LibMpvFactAttribute.Path), root, ListSink.Logger(log));
            var finder = new IntroFinder(reader, new IntroCache(root, ListSink.Logger(log)), ListSink.Logger(log));
            var files = Directory.GetFiles(folder, "*.mkv").Concat(Directory.GetFiles(folder, "*.mp4")).Order().ToList();
            var season = new IntroSeason(1, 1, Path.GetFileName(folder), files.Select((p, i) => new IntroEpisode(i + 1, p, i + 1)).ToList());
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = finder.Run(season, () => new IntroVerdict(TrickplayGo.Run, "test"), CancellationToken.None);
            log.Add($"took {watch.Elapsed}");
            foreach (var e in season.Episodes) log.Add($"E{e.Number}: {finder.Found(e.FileId, e.Path)?.ToString() ?? "none"}");
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "maru-intros-libmpv.log"), log);
            Assert.Equal(IntroOutcome.Done, result.Outcome);
            Assert.True(finder.IsDone(season));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}

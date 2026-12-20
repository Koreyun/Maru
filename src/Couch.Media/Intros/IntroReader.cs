using System.Diagnostics;
using System.Globalization;
using Couch.Core.Logging;
using Couch.Media.Playback;
using Couch.Media.Playback.Mpv;
using Serilog;

namespace Couch.Media.Intros;

/// <summary>What was read from one episode: its prints, the intro its chapters mark (if any) and its length.</summary>
public sealed record IntroReading(ushort[] Prints, IntroSpan? Marked, TimeSpan? Duration);

/// <summary>How much is read, and the silent mpv's options.</summary>
public sealed record IntroReadOptions
{
    /// <summary>Openings are looked for in this much of the start of each episode.</summary>
    public TimeSpan Length { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How long one episode's sound may take to read before it is given up.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The reading mpv's options: no picture or subtitles decoded, the first sound track mixed to
    /// mono at 8 kHz and written as fast as it decodes to a WAV file (ao=pcm, nothing is heard),
    /// no config or scripts. Reading 10 minutes takes about a second.
    /// </summary>
    public static IReadOnlyList<(string Name, string Value)> MpvOptions { get; } =
    [
        ("vid", "no"), ("sid", "no"), ("aid", "1"), ("ao", "pcm"), ("ao-pcm-waveheader", "yes"),
        ("audio-channels", "mono"), ("audio-samplerate", IntroFingerprint.SampleRate.ToString(CultureInfo.InvariantCulture)), ("audio-format", "s16"),
        ("audio-normalize-downmix", "yes"), ("replaygain", "no"), ("volume", "100"),
        ("config", "no"), ("terminal", "no"), ("idle", "no"), ("input-default-bindings", "no"), ("load-scripts", "no"), ("ytdl", "no"),
        ("sub-auto", "no"), ("audio-file-auto", "no"), ("cache", "no"), ("resume-playback", "no"),
    ];
}

/// <summary>
/// Reads the start of an episode's sound with a second, silent libmpv (see
/// <see cref="IntroReadOptions.MpvOptions"/>) into a scratch WAV file, prints it
/// (<see cref="IntroFingerprint"/>) and deletes the file. Chosen over ffmpeg, which Maru does not
/// ship. Runs on the caller's thread (the shell's low-priority worker).
/// </summary>
public sealed class IntroReader(Func<IMpv> mpvFactory, string scratchFolder, ILogger log)
{
    /// <summary>
    /// The episode's prints, or null when it could not be read (logged) or the rules said stop
    /// (<paramref name="stopped"/> is then their verdict: not a failure, it is read again later).
    /// The rules are asked while it reads, every <see cref="AskEvery"/>: while a film plays the
    /// reading is held to <see cref="IntroVerdict.MaxSpeed"/> times real time by pausing it (reading
    /// the sound reads the whole file, picture included: about 1.5 GB an hour of a 1080p episode, from
    /// the drive the film may be playing from).
    /// </summary>
    public IntroReading? Read(long fileId, string path, IntroReadOptions options, Func<IntroVerdict> ask, CancellationToken ct, out IntroVerdict? stopped)
    {
        stopped = null;
        string wav = Path.Combine(scratchFolder, $"intro-{fileId.ToString(CultureInfo.InvariantCulture)}-{Environment.ProcessId}.wav");
        var watch = Stopwatch.StartNew();
        try
        {
            Directory.CreateDirectory(scratchFolder);
            IReadOnlyList<Chapter> chapters;
            TimeSpan? duration;
            IMpv made;
            try { made = mpvFactory(); }
            catch (MpvException ex)
            {
                log.Warn($"intros: the video player could not be started ({ex.Message}); no openings until it can");
                stopped = NoPlayer;
                return null;
            }
            using (var mpv = made)
            {
                foreach (var (name, value) in IntroReadOptions.MpvOptions) mpv.SetOption(name, value);
                mpv.SetOption("ao-pcm-file", wav);
                mpv.SetOption("end", options.Length.TotalSeconds.ToString("0", CultureInfo.InvariantCulture));
                mpv.Initialize();
                mpv.Command("loadfile", path, "replace");
                chapters = [];
                duration = null;
                bool ended = false, paused = false;
                var held = TimeSpan.Zero; // time spent held back: the timeout counts only reading
                TimeSpan? lastAsk = null;
                IntroVerdict verdict = new(Couch.Media.Trickplay.TrickplayGo.Run, "start");
                while (!ended)
                {
                    ct.ThrowIfCancellationRequested();
                    if (watch.Elapsed - held > options.Timeout) return Fail(fileId, path, $"not read within {options.Timeout.TotalSeconds:0} s");
                    if (lastAsk is not { } last || watch.Elapsed - last >= AskEvery)
                    {
                        lastAsk = watch.Elapsed;
                        verdict = ask();
                        if (verdict.Go != Couch.Media.Trickplay.TrickplayGo.Run)
                        {
                            stopped = verdict;
                            log.Line($"intros: file {fileId}: reading stopped ({verdict.Why}); it is read again later");
                            return null;
                        }
                        // Ahead of the speed allowed: hold the reading until real time catches up.
                        bool ahead = verdict.MaxSpeed is { } speed && Position(mpv) is { } at && at.TotalSeconds > (watch.Elapsed.TotalSeconds + 0.5) * speed;
                        if (ahead != paused)
                        {
                            mpv.SetProperty("pause", ahead ? "yes" : "no");
                            paused = ahead;
                        }
                    }
                    var before = watch.Elapsed;
                    var e = mpv.WaitEvent(paused ? AskEvery.TotalSeconds : 0.25);
                    if (paused) held += watch.Elapsed - before;
                    switch (e.Id)
                    {
                        case MpvEventId.FileLoaded:
                            chapters = MpvPlayer.ReadNamedChapters(mpv.GetProperty);
                            if (double.TryParse(mpv.GetProperty("duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s > 0) duration = TimeSpan.FromSeconds(s);
                            break;
                        case MpvEventId.EndFile when e.EndReason == MpvEndFileReason.Error:
                            return Fail(fileId, path, MpvPlayer.Describe(e.EndError));
                        case MpvEventId.EndFile or MpvEventId.Shutdown:
                            ended = true;
                            break;
                    }
                }
            }
            var samples = ReadWav(wav);
            if (samples.Length < IntroFingerprint.SampleRate * 30) return Fail(fileId, path, $"only {samples.Length / IntroFingerprint.SampleRate} s of sound");
            var prints = IntroFingerprint.Compute(samples);
            var marked = IntroChapters.Find(chapters, duration).FirstOrDefault(s => s.Kind == SkipKind.Intro) is { } m ? new IntroSpan(m.Start, m.End) : null;
            log.Line($"intros: file {fileId}: read {samples.Length / IntroFingerprint.SampleRate} s of sound in {watch.Elapsed.TotalSeconds:0.0} s" +
                     (marked is null ? "; no intro chapter" : $"; its chapters mark the intro at {marked}"));
            return new IntroReading(prints, marked, duration);
        }
        catch (Exception ex) when (ex is MpvException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Fail(fileId, path, $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try { File.Delete(wav); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The verdict when mpv itself could not be started (not installed yet): no episode's fault.</summary>
    public static readonly IntroVerdict NoPlayer = new(Couch.Media.Trickplay.TrickplayGo.Wait, "the video player could not be started");

    /// <summary>How often the rules are asked while an episode is read.</summary>
    public static readonly TimeSpan AskEvery = TimeSpan.FromMilliseconds(250);

    private static TimeSpan? Position(IMpv mpv) =>
        double.TryParse(mpv.GetProperty("time-pos"), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s >= 0 ? TimeSpan.FromSeconds(s) : null;

    private IntroReading? Fail(long fileId, string path, string why)
    {
        log.Warn($"intros: file {fileId} ({path}) not read: {why}");
        return null;
    }

    /// <summary>The 16-bit samples of a WAV file mpv wrote (its "data" chunk; mpv writes a WAVE_FORMAT_EXTENSIBLE header).</summary>
    public static short[] ReadWav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 || bytes[0] != 'R' || bytes[1] != 'I' || bytes[2] != 'F' || bytes[3] != 'F') throw new InvalidDataException("not a WAV file");
        int at = 12;
        while (at + 8 <= bytes.Length)
        {
            int size = BitConverter.ToInt32(bytes, at + 4);
            bool data = bytes[at] == 'd' && bytes[at + 1] == 'a' && bytes[at + 2] == 't' && bytes[at + 3] == 'a';
            // mpv leaves the size 0 or too large when it stops early: the rest of the file is the sound.
            if (data)
            {
                int from = at + 8, length = size <= 0 || from + size > bytes.Length ? bytes.Length - from : size;
                var samples = new short[length / 2];
                Buffer.BlockCopy(bytes, from, samples, 0, samples.Length * 2);
                return samples;
            }
            if (size < 0) break;
            at += 8 + size + (size & 1);
        }
        throw new InvalidDataException("no sound in the WAV file");
    }
}

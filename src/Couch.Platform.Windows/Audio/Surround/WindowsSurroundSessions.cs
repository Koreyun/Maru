using Couch.Core.Audio.Surround;
using Couch.Core.Logging;
using NAudio.CoreAudioApi;
using Serilog;

namespace Couch.Platform.Windows.Audio.Surround;

/// <summary>
/// Starts <see cref="SurroundRouter"/> for Maru's player (setting SurroundAuto). Devices are found by
/// part of their Windows name among the active playback devices; nothing changes Windows' default.
/// </summary>
public sealed class WindowsSurroundSessions(ILogger log) : ISurroundSessions
{
    /// <summary>
    /// How often the front is tried while something else still has the TV's device (a stream the
    /// player or the interface sounds have not closed yet), and how long apart (2026-12-13: a Plex
    /// film opened just after another played as before, "already in exclusive use").
    /// </summary>
    public const int FrontTries = 5;
    public static readonly TimeSpan FrontRetry = TimeSpan.FromMilliseconds(800);

    public ISurroundSession? Start(SurroundSetup setup, out string why) => Start(setup, spread: false, null, out why);

    public ISurroundSession? StartMusic(SurroundSetup setup, out string why) => Start(setup, spread: true, null, out why);

    public ISurroundSession? StartMusic(SurroundSetup setup, Func<bool> split, out string why) => Start(setup, spread: true, split, out why);

    private Session? Start(SurroundSetup setup, bool spread, Func<bool>? split, out string why)
    {
        for (int attempt = 1; ; attempt++)
        {
            var router = Open(ref setup, null, spread, out why, out string virtualId, out _, out _, split);
            if (router is not null) return new Session(router, setup, virtualId, log);
            // Music is tried again by itself a minute later; a film opening meanwhile must not wait for it.
            if (attempt >= (spread ? 2 : FrontTries) || !why.Contains("front device", StringComparison.Ordinal)) return null;
            log.Line($"surround: the front is busy (try {attempt} of {FrontTries}); trying again in {FrontRetry.TotalMilliseconds:0} ms");
            Thread.Sleep(FrontRetry);
        }
    }

    public string? FindVirtualDevice(SurroundSetup setup)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            return en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                .FirstOrDefault(d => d.FriendlyName.Contains(setup.Virtual, StringComparison.OrdinalIgnoreCase))?.ID;
        }
        catch (Exception ex)
        {
            log.Line("surround: could not look for the virtual device: " + ex.Message);
            return null;
        }
    }

    public ISurroundSync? StartSync(SurroundSetup setup, SurroundSyncSound sound, out string why)
    {
        LineUpSource source;
        try { source = new LineUpSource(sound); }
        catch (Exception ex) { why = ex.Message; return null; }
        var router = Open(ref setup, source, false, out why, out _, out bool left, out bool right);
        if (router is null) return null;
        log.Line($"surround: speaker sync started, {sound} ({setup.Describe()})");
        return new Sync(router, setup, source, left, right, log);
    }

    /// <summary>The setup with <see cref="SurroundSetup.OnePair"/> on when left and right came out as one device.</summary>
    public static SurroundSetup OnePair(SurroundSetup setup, string? leftId, string? rightId) =>
        setup with { OnePair = leftId is not null && string.Equals(leftId, rightId, StringComparison.OrdinalIgnoreCase) };

    /// <summary>
    /// The router for the player (from the virtual device) or for the Speaker sync page (its own
    /// sound, no virtual device needed); null with the reason when it cannot start.
    /// </summary>
    private SurroundRouter? Open(ref SurroundSetup setup, ISurroundSource? sound, bool spread, out string why, out string virtualId, out bool hasLeft, out bool hasRight, Func<bool>? split = null)
    {
        bool sync = sound is not null;
        virtualId = "";
        hasLeft = hasRight = false;
        try
        {
            using var en = new MMDeviceEnumerator();
            var all = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            MMDevice? Find(string part) => part.Length == 0 ? null
                : all.FirstOrDefault(d => d.FriendlyName.Contains(part, StringComparison.OrdinalIgnoreCase));
            var front = Find(setup.Front);
            var virt = Find(setup.Virtual);
            var left = Find(setup.Left);
            var right = Find(setup.Right);
            if (front is null) { why = $"no playback device matching '{setup.Front}' (the TV may be off)"; return null; }
            if (virt is null && !sync) { why = $"no playback device matching '{setup.Virtual}' (the virtual device)"; return null; }
            hasLeft = left is not null;
            hasRight = right is not null;
            // Both surrounds on one stereo device: a stream each, on its own side (SurroundSwapPair turns them round).
            setup = OnePair(setup, left?.ID, right?.ID);
            if (setup.OnePair) log.Line($"surround: {left!.FriendlyName} plays both surrounds, the left one on its {(setup.SwapPair ? "right" : "left")} channel (setting SurroundSwapPair = {setup.SwapPair})");
            if (setup.Left.Length > 0 && left is null) log.Line($"surround: no device matching '{setup.Left}'; the left surround plays from the front");
            if (setup.Right.Length > 0 && right is null) log.Line($"surround: no device matching '{setup.Right}'; the right surround plays from the front");

            string ffmpeg = "";
            if (setup.DolbyDigital)
            {
                ffmpeg = DolbyDigitalEncoder.Find(setup.Ffmpeg.Length > 0 ? setup.Ffmpeg : null) ?? "";
                if (ffmpeg.Length == 0) log.Line("surround: ffmpeg not found (setting SurroundFfmpeg); the front plays stereo");
            }

            var router = new SurroundRouter(new SurroundRouterOptions
            {
                VirtualId = sync ? "" : virt!.ID,
                Source = sound,
                SpreadStereo = spread,
                VoiceSplit = split,
                AiSplit = setup.AiSplit,
                Mix = setup.Mix,
                FrontId = front.ID, LeftId = left?.ID ?? "", RightId = right?.ID ?? "",
                FrontDelayMs = setup.FrontDelayMs, LeftDelayMs = setup.LeftDelayMs, RightDelayMs = setup.RightDelayMs,
                FrontDolbyDigitalFfmpeg = ffmpeg,
                SteadyDolbyDigital = setup.SteadyDolbyDigital,
            }, log);
            try { router.Start(); }
            catch { router.Dispose(); throw; }
            why = "";
            virtualId = virt?.ID ?? "";
            return router;
        }
        catch (Exception ex)
        {
            why = ex.Message;
            return null;
        }
    }

    /// <summary>The Speaker sync page's sound: delays, volumes and on/off change as it plays.</summary>
    private sealed class Sync(SurroundRouter router, SurroundSetup setup, LineUpSource source, bool left, bool right, ILogger log) : ISurroundSync
    {
        private readonly object _gate = new();
        private SurroundMix _mix = setup.Mix;
        private int _disposed;

        public bool Has(SurroundOutput speaker) => speaker switch { SurroundOutput.Left => left, SurroundOutput.Right => right, _ => true };

        public void SetDelay(SurroundOutput speaker, int ms) => router.SetDelay(speaker, ms);

        public void SetLevel(SurroundOutput speaker, int db) => Change(speaker, t => t with { GainDb = db }, $"volume {db} dB");

        public void SetMuted(SurroundOutput speaker, bool muted) => Change(speaker, t => t with { Muted = muted }, muted ? "off" : "on");

        public void SetFollow(double db, bool muted)
        {
            lock (_gate)
            {
                if (_mix.FollowDb == db && _mix.FollowMuted == muted) return;
                _mix = _mix with { FollowDb = db, FollowMuted = muted };
                router.SetMix(_mix);
            }
        }

        public bool SetSound(SurroundSyncSound sound)
        {
            try { source.Play(sound); }
            catch (Exception ex) { log.Line($"surround: speaker sync: {sound} can't play: {ex.Message}"); return false; }
            log.Line($"surround: speaker sync: {sound}");
            return true;
        }

        private void Change(SurroundOutput speaker, Func<OutputTrim, OutputTrim> change, string what)
        {
            lock (_gate)
            {
                _mix = speaker switch
                {
                    SurroundOutput.Left => _mix with { Left = change(_mix.Left) },
                    SurroundOutput.Right => _mix with { Right = change(_mix.Right) },
                    _ => _mix with { Front = change(_mix.Front) },
                };
                router.SetMix(_mix);
            }
            log.Line($"surround: speaker sync: {speaker} {what}");
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { router.Dispose(); log.Line("surround: speaker sync stopped"); }
            catch (Exception ex) { log.Line("surround: speaker sync stop: " + ex.Message); }
        }
    }

    private sealed class Session(SurroundRouter router, SurroundSetup setup, string virtualId, ILogger log) : ISurroundSession
    {
        private readonly object _gate = new();
        private SurroundMix _mix = setup.Mix;
        private int _disposed;
        public string VirtualDeviceId => virtualId;

        public TimeSpan AddedDelay => router.AddedDelay;

        public void SetChannelLevel(SurroundBus channel, int db)
        {
            lock (_gate)
            {
                var levels = Enumerable.Range(0, 6).Select(i => i < _mix.ChannelDb.Count ? _mix.ChannelDb[i] : 0).ToArray();
                levels[(int)channel] = Math.Clamp(db, SurroundAuto.MinLevelDb, SurroundAuto.MaxLevelDb);
                _mix = _mix with { ChannelDb = levels };
                router.SetMix(_mix);
            }
            log.Line($"surround: {SurroundAuto.ChannelName(channel)} {db} dB");
        }

        public void SetFollow(double db, bool muted)
        {
            lock (_gate)
            {
                if (_mix.FollowDb == db && _mix.FollowMuted == muted) return;
                _mix = _mix with { FollowDb = db, FollowMuted = muted };
                router.SetMix(_mix);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { router.Dispose(); }
            catch (Exception ex) { log.Line("surround: stop: " + ex.Message); }
        }
    }
}

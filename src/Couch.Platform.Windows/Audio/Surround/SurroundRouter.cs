using System.Diagnostics;
using System.Runtime.InteropServices;
using Couch.Core.Audio.Surround;
using Couch.Core.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Serilog;

namespace Couch.Platform.Windows.Audio.Surround;

/// <summary>What the router plays from: the virtual device's loopback, or a generated source (self test).</summary>
public interface ISurroundSource
{
    int Channels { get; }
    int SampleRate { get; }
    uint ChannelMask { get; }

    /// <summary>Fills interleaved float frames; called from a timer thread at real-time pace.</summary>
    void Fill(Span<float> interleaved, int frames);
}

public sealed record SurroundRouterOptions
{
    /// <summary>The virtual playback device games send 5.1 to (its endpoint ID). Ignored when a source is given.</summary>
    public string VirtualId { get; init; } = "";
    public required string FrontId { get; init; }
    public string LeftId { get; init; } = "";
    public string RightId { get; init; } = "";
    public SurroundMix Mix { get; init; } = new();
    public int FrontDelayMs { get; init; }
    public int LeftDelayMs { get; init; }
    public int RightDelayMs { get; init; }

    /// <summary>The virtual device carries stereo music: spread over every speaker by <see cref="StereoUpmix"/> before the mix.</summary>
    public bool SpreadStereo { get; init; }

    /// <summary>
    /// With <see cref="SpreadStereo"/>: the voices are pulled out to the centre while this says so
    /// (<see cref="VoiceUpmix"/>, setting SurroundAiSplit). Null: the plain spread.
    /// </summary>
    public Func<bool>? VoiceSplit { get; init; }

    /// <summary>With <see cref="VoiceSplit"/>: the AI voice split (<see cref="VoiceUpmix"/>) rather than the receiver-style upmix
    /// (<see cref="SpectralUpmix"/>; setting SurroundUpmixStyle).</summary>
    public bool AiSplit { get; init; }

    /// <summary>The voice split's model; null loads <see cref="OnnxVoiceSeparator"/> (tests give their own). The router disposes it.</summary>
    public Func<IVoiceSeparator?>? Separator { get; init; }

    /// <summary>Each output's WASAPI buffer (shared mode, event driven).</summary>
    public int OutputBufferMs { get; init; } = 20;

    /// <summary>
    /// Kept in every ring on top of its delay. It must cover the output's first read (its whole
    /// buffer at once) plus one late capture packet: 20 ms left the rings running dry on the
    /// self test, so 30.
    /// </summary>
    public int SafetyMs { get; init; } = 30;

    /// <summary>
    /// The front as Dolby Digital 5.1 (encoded by ffmpeg.exe at this path) instead of stereo PCM:
    /// a soundbar behind a TV's HDMI ARC then gets a discrete centre and LFE. The front device is
    /// opened exclusive with the IEC 61937 Dolby Digital format. Empty: stereo PCM, phantom centre.
    /// </summary>
    public string FrontDolbyDigitalFfmpeg { get; init; } = "";

    /// <summary>How often a lost output is tried again (Bluetooth that walked off, HDMI that went away).</summary>
    public int ReconnectSeconds { get; init; } = 3;

    /// <summary>A generated source instead of the virtual device (the self test; nothing has to be the default).</summary>
    public ISurroundSource? Source { get; init; }

    /// <summary>
    /// A generated sound played in place of the virtual device's while
    /// <see cref="SurroundRouter.OverlayOn"/>.
    /// </summary>
    public ISurroundSource? Overlay { get; init; }

    /// <summary>
    /// Even out the Dolby Digital front's delay so it is the same on every start (a workaround, logged;
    /// setting SurroundSteadyDolbyDigital). Off: it lands anywhere in a 32 ms range.
    /// </summary>
    public bool SteadyDolbyDigital { get; init; } = true;
}

/// <summary>
/// The surround router: WASAPI loopback of a virtual 5.1 playback device (VB-CABLE's "CABLE Input"
/// set to 5.1 in the Sound panel, or any other), mixed by <see cref="SurroundMixer"/> into three
/// real devices, each behind its own <see cref="DelayRing"/> and drift control.
///
/// Off unless started: nothing here changes a default device. Every start, stop, loss and return
/// is logged with the devices and formats. A device that fails is folded into the front (the
/// mixer's downmix) and tried again every few seconds; nothing else stops.
/// </summary>
public sealed class SurroundRouter : IDisposable
{
    private readonly SurroundRouterOptions _o;
    private readonly ILogger _log;
    private readonly MMDeviceEnumerator _devices = new();
    private readonly Output?[] _outputs = new Output?[3];
    private WasapiRecorder? _capture;
    private Thread? _sourceThread;
    private volatile bool _running;
    private bool _stopped; // under _life
    private volatile bool _captureLost;
    private int _channels;

    // Held while an output is opened again and while everything is closed, so a device is never
    // opened behind a stop. Never taken by the audio threads.
    private readonly object _life = new();
    private SurroundMixer? _mixer;
    private StereoUpmix? _upmix;
    private VoiceUpmix? _voiceUpmix;
    private SpectralUpmix? _spectral;
    private IVoiceSeparator? _separator;
    private float[] _spread = [];
    private SurroundLayout? _layout;
    private int _rate;
    private float[] _front = [], _left = [], _right = [];
    private Timer? _reconnect;
    private readonly object _mixGate = new();
    private long _sourceFrames;
    private float[] _silence = [];
    private float[] _overlayBuf = [];
    private WasapiOut? _keepAlive;

    /// <summary>Play <see cref="SurroundRouterOptions.Overlay"/> instead of the virtual device's sound.</summary>
    public bool OverlayOn { get; set; }
    private static readonly Guid IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71"); // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT

    public SurroundRouter(SurroundRouterOptions options, ILogger log)
    {
        _o = options;
        _log = log;
    }

    public SurroundLayout? SourceLayout => _layout;

    /// <summary>How much later the voice split plays everything (zero without it).</summary>
    public TimeSpan AddedDelay => _voiceUpmix?.Latency ?? _spectral?.Latency ?? TimeSpan.Zero;
    public SurroundMixer? Mixer => _mixer;
    public long SourceFrames => Interlocked.Read(ref _sourceFrames);

    public void Start()
    {
        var ids = new[] { _o.FrontId, _o.LeftId, _o.RightId };
        if (_o.Source is null)
        {
            if (_o.VirtualId.Length == 0) throw new InvalidOperationException("no virtual device given");
            // The router would hear itself: its own output fed back into its input, forever.
            if (ids.Any(id => string.Equals(id, _o.VirtualId, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("an output is the virtual device itself (that would feed the router back into itself)");
        }

        int channels; uint mask;
        if (_o.Source is { } src)
        {
            _rate = src.SampleRate; channels = src.Channels; mask = src.ChannelMask;
        }
        else
        {
            var virt = _devices.GetDevice(_o.VirtualId);
            _capture = NewCapture(virt);
            var wf = _capture.WaveFormat;
            if (wf.Encoding != WaveFormatEncoding.IeeeFloat && !(wf is WaveFormatExtensible e && e.SubFormat == IeeeFloatSubtype))
                throw new InvalidOperationException($"the virtual device's format is {wf}; the router reads 32-bit float (Windows' shared-mode default)");
            _rate = wf.SampleRate; channels = wf.Channels;
            mask = wf is WaveFormatExtensible x ? (uint)Convert.ToInt64((object)x.ChannelMask) : 0;
            _log.Line($"surround: virtual device {virt.FriendlyName}: {wf.Channels} ch {wf.SampleRate} Hz");
        }
        _channels = channels;
        if (_o.SpreadStereo && _o.VoiceSplit is { } upmix && !_o.AiSplit)
        {
            _spectral = new SpectralUpmix(_rate, upmix);
            _log.Line($"surround: stereo upmixed to 5.1 like a receiver (the source's first two of {channels} channels): voices and the middle to the centre, " +
                      $"the room to the surrounds, nothing in two places (setting SurroundUpmixStyle {SurroundAuto.UpmixReceiver}; now {(upmix() ? "on" : "off")}); everything {_spectral.Latency.TotalMilliseconds:0.0} ms later");
            (channels, mask) = (StereoUpmix.Channels, StereoUpmix.Mask);
        }
        else if (_o.SpreadStereo && _o.VoiceSplit is { } split)
        {
            string why = "";
            _separator = _o.Separator is { } make ? make() : OnnxVoiceSeparator.TryLoad(_log, out why);
            if (_separator is null) _log.Line($"surround: {(why.Length > 0 ? why : "no voice split given")}; stereo is spread without it");
            _voiceUpmix = new VoiceUpmix(_rate, _separator, split, _log.Line);
            _log.Line($"surround: stereo spread to 5.1 (the source's first two of {channels} channels), the voices to the centre while setting SurroundAiSplit is on " +
                      $"(now {(split() ? "on" : "off")}); everything {_voiceUpmix.Latency.TotalMilliseconds:0} ms later");
            (channels, mask) = (StereoUpmix.Channels, StereoUpmix.Mask);
        }
        else if (_o.SpreadStereo)
        {
            _upmix = new StereoUpmix(_rate);
            _log.Line($"surround: stereo music spread to 5.1 (the source's first two of {channels} channels)");
            (channels, mask) = (StereoUpmix.Channels, StereoUpmix.Mask);
        }
        _layout = SurroundLayout.From(channels, mask);
        _log.Line($"surround: source is {_layout.Describe()}" + (_layout.HasSurround ? "" : " (no surround channels: the surround speakers stay silent; Windows' Sound panel sets the device to 5.1)"));
        var unrouted = _layout.Unrouted().ToList();
        if (unrouted.Count > 0) _log.Line($"surround: source channels with no place (dropped): {string.Join(", ", unrouted)}");

        _outputs[0] = Open(SurroundOutput.Front, _o.FrontId, _o.FrontDelayMs);
        _outputs[1] = _o.LeftId.Length > 0 ? Open(SurroundOutput.Left, _o.LeftId, _o.LeftDelayMs) : null;
        _outputs[2] = _o.RightId.Length > 0 ? Open(SurroundOutput.Right, _o.RightId, _o.RightDelayMs) : null;
        if (_outputs[0] is null || _outputs[0]!.Failed) throw new InvalidOperationException("the front device could not be opened");

        var mixSettings = _o.FrontDolbyDigitalFfmpeg.Length > 0 ? _o.Mix with { DiscreteFront = true } : _o.Mix;
        _mixer = new SurroundMixer(_layout, mixSettings, _outputs[0]!.Channels, _outputs[1]?.Channels ?? 2, _outputs[2]?.Channels ?? 2);
        for (int i = 1; i < 3; i++) _mixer.SetAvailable((SurroundOutput)i, _outputs[i] is { Failed: false });
        _log.Line($"surround: front is {(_mixer.FrontIsDiscrete ? "discrete (centre and LFE on their own channels)" : "stereo with a phantom centre (not discrete)")}");

        _running = true;
        foreach (var o in _outputs) o?.Play();
        if (_capture is not null)
        {
            Listen(_capture);
            if (_o.Overlay is not null)
            {
                // Loopback hands over nothing while nothing plays on the device, so the overlay keeps one silent stream on it.
                _keepAlive = new WasapiOut(_devices.GetDevice(_o.VirtualId), AudioClientShareMode.Shared, true, 20);
                _keepAlive.Init(new SilenceProvider(_capture.WaveFormat));
                _keepAlive.Play();
            }
        }
        else
        {
            _sourceThread = new Thread(() => RunSource(_o.Source!)) { IsBackground = true, Name = "surround source", Priority = ThreadPriority.AboveNormal };
            _sourceThread.Start();
        }
        _reconnect = new Timer(_ => Reconnect(), null, TimeSpan.FromSeconds(_o.ReconnectSeconds), TimeSpan.FromSeconds(_o.ReconnectSeconds));
        _log.Line("surround: router started");
    }

    // Event driven with a 20 ms buffer: 10 ms packets as they come. The classic loopback capture
    // polls a 100 ms buffer and delivered 50 ms bursts, which ran the rings dry.
    private static WasapiRecorder NewCapture(MMDevice virt) =>
        new WasapiRecorderBuilder().WithDevice(virt).WithSharedMode().WithLoopbackCapture().WithEventSync().WithBufferLength(20).Build();

    private void Listen(WasapiRecorder capture)
    {
        int channels = _channels;
        capture.DataAvailable += (buffer, flags, _, _) =>
        {
            var floats = MemoryMarshal.Cast<byte, float>(buffer);
            int frames = floats.Length / channels;
            if (OverlayOn && _o.Overlay is { } ov && ov.Channels == channels)
            {
                if (_overlayBuf.Length < floats.Length) _overlayBuf = new float[floats.Length];
                ov.Fill(_overlayBuf, frames);
                Route(_overlayBuf.AsSpan(0, frames * channels), frames);
                return;
            }
            // AUDCLNT_BUFFERFLAGS_SILENT: the data is not to be read, it is silence.
            if ((Convert.ToInt32(flags) & 0x2) != 0)
            {
                if (_silence.Length < floats.Length) _silence = new float[floats.Length];
                Route(_silence.AsSpan(0, floats.Length), frames);
            }
            else Route(floats, frames);
        };
        capture.RecordingStopped += (_, e) =>
        {
            if (!_running) return;
            _captureLost = true;
            _log.Line($"surround: capture stopped: {e.Exception?.Message ?? "no reason given"}; opened again in up to {_o.ReconnectSeconds} s");
        };
        capture.StartRecording();
    }

    private string? _captureProblem;

    /// <summary>The virtual device's sound again after it stopped (its driver restarted, its format was set anew).</summary>
    private void ReopenCapture()
    {
        WasapiRecorder? fresh = null;
        try
        {
            fresh = NewCapture(_devices.GetDevice(_o.VirtualId));
            var wf = fresh.WaveFormat;
            // Everything after it (layout, rings) is built for the format it started with.
            if (wf.Channels != _channels || wf.SampleRate != _rate)
                throw new InvalidOperationException($"the virtual device is {wf.Channels} ch {wf.SampleRate} Hz now, not {_channels} ch {_rate} Hz; surround has to be started again");
            var old = _capture;
            _capture = fresh;
            _captureLost = false;
            try { old?.Dispose(); } catch (Exception ex) { _log.Line("surround: old capture: " + ex.Message); }
            Listen(fresh);
            _captureProblem = null;
            _log.Line("surround: the virtual device's sound is back");
        }
        catch (Exception ex)
        {
            _captureLost = true;
            if (!ReferenceEquals(fresh, _capture)) fresh?.Dispose();
            if (ex.Message != _captureProblem) _log.Line("surround: the virtual device could not be opened again: " + ex.Message);
            _captureProblem = ex.Message;
        }
    }

    private void RunSource(ISurroundSource src)
    {
        int block = src.SampleRate / 100; // 10 ms, as WASAPI's loopback delivers
        var buf = new float[block * src.Channels];
        var clock = Stopwatch.StartNew();
        long sent = 0;
        while (_running)
        {
            long due = (long)(clock.Elapsed.TotalSeconds * src.SampleRate);
            while (sent + block <= due && _running)
            {
                src.Fill(buf, block);
                Route(buf, block);
                sent += block;
            }
            Thread.Sleep(2);
        }
    }

    private void Route(ReadOnlySpan<float> source, int frames)
    {
        if (frames <= 0 || _mixer is null) return;
        lock (_mixGate)
        {
            Ensure(ref _front, frames * _mixer.OutputChannels(SurroundOutput.Front));
            Ensure(ref _left, frames * _mixer.OutputChannels(SurroundOutput.Left));
            Ensure(ref _right, frames * _mixer.OutputChannels(SurroundOutput.Right));
            if (_upmix is { } upmix)
            {
                Ensure(ref _spread, frames * StereoUpmix.Channels);
                upmix.Process(source, _channels, frames, _spread);
                source = _spread;
            }
            else if (_spectral is { } spectral)
            {
                Ensure(ref _spread, frames * StereoUpmix.Channels);
                spectral.Process(source, _channels, frames, _spread);
                source = _spread;
            }
            else if (_voiceUpmix is { } voices)
            {
                Ensure(ref _spread, frames * StereoUpmix.Channels);
                voices.Process(source, _channels, frames, _spread);
                source = _spread;
            }
            _mixer.Process(source, frames, _front, _left, _right);
            _outputs[0]?.Ring.Write(_front, frames);
            if (_outputs[1] is { Failed: false } l) l.Ring.Write(_left, frames);
            if (_outputs[2] is { Failed: false } r) r.Ring.Write(_right, frames);
        }
        Interlocked.Add(ref _sourceFrames, frames);
    }

    private static void Ensure(ref float[] a, int n) { if (a.Length < n) a = new float[n]; }

    private Output? Open(SurroundOutput which, string id, int delayMs)
    {
        var o = new Output(which, id, Math.Clamp(delayMs, 0, OutputTiming.MaxDelayMs), this);
        o.TryOpen();
        return o;
    }

    private void Reconnect()
    {
        // One at a time (an open can take longer than the timer's turn), and never behind a stop.
        if (!Monitor.TryEnter(_life)) return;
        try
        {
            if (_captureLost && _running) ReopenCapture();
            for (int i = 0; i < 3 && _running; i++)
            {
                var o = _outputs[i];
                if (o is null || !o.Failed || !o.TryOpen()) continue;
                o.Play();
                if (o.Failed) continue; // opened but would not play: said by Lost, tried again
                Available(o.Which, true);
                _log.Line($"surround: {o.Which} is back ({o.Name}); its channel leaves the front again");
            }
        }
        finally { Monitor.Exit(_life); }
    }

    // Under the mix's lock: the gains are rebuilt while a block may be mixed.
    private void Available(SurroundOutput which, bool available) { lock (_mixGate) _mixer?.SetAvailable(which, available); }

    internal void Lost(Output o, string why)
    {
        if (!_running) return;
        Available(o.Which, false);
        _log.Line($"surround: lost {o.Which} ({o.Name}): {why}; its channel is folded into the front until it is back");
        OutputLost?.Invoke(o.Which, why);
    }

    /// <summary>An output dropped (the user is told; the router keeps going).</summary>
    public event Action<SurroundOutput, string>? OutputLost;

    /// <summary>Changes the mix (gains, mute, swap) while playing.</summary>
    public void SetMix(SurroundMix mix) { lock (_mixGate) _mixer?.SetMix(_o.FrontDolbyDigitalFfmpeg.Length > 0 ? mix with { DiscreteFront = true } : mix); }

    /// <summary>Changes one output's added delay while playing (1 ms steps, 0 to 1000).</summary>
    public void SetDelay(SurroundOutput which, int ms)
    {
        var o = _outputs[(int)which];
        if (o is null) return;
        o.DelayMs = Math.Clamp(ms, 0, OutputTiming.MaxDelayMs);
        // A speaker that never opened has no ring yet: it takes the delay when it opens.
        o.RingOrNull?.SetTarget(o.TargetFrames);
        _log.Line($"surround: {which} delay {o.DelayMs} ms");
    }

    public sealed record OutputStatus(SurroundOutput Which, string Name, bool Playing, int Channels, int SampleRate,
        int DelayMs, double FillMs, double DriftPpm, long Underruns, long Overruns, int DeviceLatencyMs);

    /// <summary>The Dolby Digital front's encoder, for diagnostics: its waiting bitstream, starved reads and dropped bursts.</summary>
    public string? DolbyDigitalStatus() => _outputs[0]?.DolbyDigitalStatus();

    public IReadOnlyList<OutputStatus> Status() =>
        _outputs.Where(o => o is not null).Select(o => o!.Snapshot()).ToList();

    public void Stop()
    {
        // At once, so the threads let go; then wait for an output being opened right now.
        _running = false;
        lock (_life)
        {
            if (_stopped) return;
            _stopped = true;
            StopAll();
        }
    }

    // After a start that failed half way too: what it had opened (the front's device, ffmpeg.exe) is let go.
    private void StopAll()
    {
        _reconnect?.Dispose();
        try { _keepAlive?.Stop(); _keepAlive?.Dispose(); } catch (Exception ex) { _log.Line("surround: keep-alive stop: " + ex.Message); }
        _keepAlive = null;
        try { _capture?.StopRecording(); } catch (Exception ex) { _log.Line("surround: capture stop: " + ex.Message); }
        _sourceThread?.Join(500);
        foreach (var o in _outputs) o?.Close();
        _capture?.Dispose();
        _capture = null;
        // After the capture: no block is being mixed with it any more.
        lock (_mixGate)
        {
            _separator?.Dispose();
            _separator = null;
        }
        _log.Line("surround: router stopped, every device released");
    }

    public void Dispose()
    {
        Stop();
        _devices.Dispose();
    }

    /// <summary>One physical device: its WASAPI stream, its ring and its state.</summary>
    internal sealed class Output(SurroundOutput which, string id, int delayMs, SurroundRouter router) : IWaveProvider
    {
        private WasapiOut? _out;
        private DelayRing? _ring;
        private DolbyDigitalEncoder? _dd;
        private int _ddLost; // times ffmpeg ended while it played
        private float[] _ddPcm = [];
        private WaveFormat _format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        private long _lastRead = Stopwatch.GetTimestamp();
        private int _latencyMs;
        private string? _lastError;

        public SurroundOutput Which => which;
        public string Name { get; private set; } = id;
        public int DelayMs { get; set; } = delayMs;
        public bool Failed { get; private set; } = true;
        public int Channels { get; private set; } = 2;
        public DelayRing Ring => _ring!;
        public DelayRing? RingOrNull => _ring;
        public WaveFormat WaveFormat => _format;

        /// <summary>Dolby Digital, until ffmpeg has ended this many times while playing: then stereo, which needs no ffmpeg.</summary>
        private const int DolbyDigitalTries = 3;

        private bool WantsDolbyDigital => which == SurroundOutput.Front && router._o.FrontDolbyDigitalFfmpeg.Length > 0 && _ddLost < DolbyDigitalTries && !_ddRefused;

        private bool _ddRefused; // the device itself does not take Dolby Digital

        /// <summary>Whether the device says no to Dolby Digital itself, rather than being busy now (which passes).</summary>
        private bool RefusesDolbyDigital()
        {
            try
            {
                using var dev = router._devices.GetDevice(id);
                return dev.State == DeviceState.Active
                    && !dev.AudioClient.IsFormatSupported(AudioClientShareMode.Exclusive, new WaveFormatExtensible(48000, 16, 2, DolbyDigitalEncoder.Subtype, 16, 0x3));
            }
            catch (Exception) { return false; } // busy, or gone
        }

        /// <summary>
        /// The delay plus the safety margin. A Dolby Digital front reads in exclusive-mode periods and ran
        /// dry about once a second with the plain margin, so it keeps 20 ms more.
        /// </summary>
        public int TargetFrames => (int)((long)(DelayMs + router._o.SafetyMs + (WantsDolbyDigital ? 20 : 0)) * router._rate / 1000) + _ddTopUpFrames;

        // Dolby Digital: PCM delay added once the encoder's start backlog is cut, so bitstream waiting plus
        // this averages 1.5 bursts and the front's delay is the same on every start (setting SurroundSteadyDolbyDigital).
        private int _ddTopUpFrames;
        private bool _ddSettled;

        public bool TryOpen()
        {
            try
            {
                var dev = router._devices.GetDevice(id);
                if (dev.State != DeviceState.Active) throw new InvalidOperationException("not connected (" + dev.State + ")");
                Name = dev.FriendlyName;
                var mix = dev.AudioClient.MixFormat;
                bool dd = WantsDolbyDigital;
                int outRate = dd ? 48000 : mix.SampleRate;
                // Bluetooth A2DP is stereo; a hands-free (HFP) endpoint or a smart speaker can be mono: whatever
                // the device's own mix format says is what it gets (SurroundMixer handles 1 channel).
                // Dolby Digital: six channels in (FL FR C LFE SL SR), two 16-bit IEC 61937 channels out.
                // The old stream goes before the format and ring it reads from change.
                _out?.Dispose(); _out = null;
                _dd?.Dispose(); _dd = null;
                _ddSettled = false; _ddTopUpFrames = 0;
                // Under the mix's lock: a block being mixed is written to rings of the channel counts it was mixed for.
                lock (router._mixGate)
                {
                    Channels = dd ? 6 : mix.Channels;
                    _format = dd
                        ? new WaveFormatExtensible(48000, 16, 2, DolbyDigitalEncoder.Subtype, 16, 0x3)
                        : WaveFormat.CreateIeeeFloatWaveFormat(mix.SampleRate, mix.Channels);
                    // A new ring each time: what a lost device held is stale, and it fills back to its delay first.
                    _ring = new DelayRing(Channels, router._rate, TargetFrames, outRate);
                    router._mixer?.SetOutputChannels(which, Channels);
                }
                if (which == SurroundOutput.Front && !dd && _ddLost >= DolbyDigitalTries)
                    router._log.Line($"surround: ffmpeg ended {_ddLost} times; the front plays stereo from here on");
                _dd = dd ? new DolbyDigitalEncoder(router._o.FrontDolbyDigitalFfmpeg) : null;
                _out = new WasapiOut(dev, dd ? AudioClientShareMode.Exclusive : AudioClientShareMode.Shared, true, router._o.OutputBufferMs);
                _out.PlaybackStopped += (_, e) =>
                {
                    if (!router._running) return;
                    Failed = true;
                    router.Lost(this, e.Exception?.Message ?? "playback stopped");
                };
                _out.Init(this);
                _latencyMs = router._o.OutputBufferMs;
                Failed = false;
                _lastError = null;
                router._log.Line(dd
                    ? $"surround: {which} -> {Name} as Dolby Digital 5.1 (exclusive, IEC 61937), delay {DelayMs} ms"
                    : $"surround: {which} -> {Name} ({mix.Channels} ch {mix.SampleRate} Hz), delay {DelayMs} ms");
                return true;
            }
            catch (Exception ex)
            {
                // Each new reason once: a device gone for minutes is retried every few seconds.
                if (ex.Message != _lastError) router._log.Line($"surround: {which} ({Name}) could not open: {ex.Message}");
                _lastError = ex.Message;
                Failed = true;
                // Nothing half open stays (ffmpeg.exe waiting for sound that never comes).
                try { _out?.Dispose(); } catch { }
                _out = null;
                bool asDolbyDigital = _dd is not null;
                _dd?.Dispose();
                _dd = null;
                if (asDolbyDigital && RefusesDolbyDigital())
                {
                    _ddRefused = true;
                    router._log.Line($"surround: {which} ({Name}) does not take Dolby Digital; it plays stereo with a phantom centre");
                    return TryOpen();
                }
                return false;
            }
        }

        public void Play() { try { if (!Failed) _out?.Play(); } catch (Exception ex) { Failed = true; router.Lost(this, ex.Message); } }

        public void Close() { try { _out?.Stop(); } catch { } _out?.Dispose(); _out = null; _dd?.Dispose(); _dd = null; }

        public bool DolbyDigital => _dd is not null;

        public string? DolbyDigitalStatus() => _dd is { } d
            ? $"Dolby Digital: {d.BufferedFrames * 1000.0 / 48000:0} ms waiting, {d.Starved} starved reads, {d.DroppedBursts} bursts dropped, encoder {(d.Running ? "running" : "stopped")}"
            : null;

        public int Read(Span<byte> buffer)
        {
            int count = buffer.Length;
            long now = Stopwatch.GetTimestamp();
            double elapsed = (now - _lastRead) / (double)Stopwatch.Frequency;
            _lastRead = now;
            if (_dd is { } dd)
            {
                // The device's clock drives the encoder: as many PCM frames in as bitstream frames out.
                if (!dd.Running && !Failed && router._running)
                {
                    // Nothing more comes out: the front would be silent for the rest of the film.
                    Failed = true;
                    _ddLost++;
                    ThreadPool.QueueUserWorkItem(_ => router.Lost(this, "ffmpeg ended"));
                }
                int ddFrames = buffer.Length / 4;
                if (_ddPcm.Length < ddFrames * 6) _ddPcm = new float[ddFrames * 6];
                _ring!.Read(_ddPcm, ddFrames, elapsed);
                dd.Write(_ddPcm.AsSpan(0, ddFrames * 6));
                if (!_ddSettled && dd.SettledBytes is { } settled)
                {
                    _ddSettled = true;
                    if (router._o.SteadyDolbyDigital)
                    {
                        // Waiting swings by a burst as bursts arrive, so its average is held at 1.5 bursts (48 ms).
                        _ddTopUpFrames = (int)Math.Max(0, (3L * DolbyDigitalEncoder.BurstBytes / 2 - settled) / 4);
                        _ring.SetTarget(TargetFrames);
                        router._log.Line($"surround: {which} Dolby Digital settled with {settled / 4 / 48.0:0.0} ms waiting; {_ddTopUpFrames / 48.0:0.0} ms added so it is 48 ms every start");
                    }
                    else router._log.Line($"surround: {which} Dolby Digital settled with {settled / 4 / 48.0:0.0} ms waiting (SurroundSteadyDolbyDigital off: not evened out)");
                }
                dd.Read(buffer);
                return count;
            }
            var floats = MemoryMarshal.Cast<byte, float>(buffer);
            int frames = floats.Length / Channels;
            _ring!.Read(floats, frames, elapsed);
            return count; // always full: silence while filling, so WASAPI never stops on its own
        }

        public OutputStatus Snapshot() => new(which, Name, !Failed, Channels, _format.SampleRate, DelayMs,
            _ring is null ? 0 : _ring.Fill * 1000.0 / router._rate,
            _ring is null ? 0 : (_ring.Drift.Ratio - 1) * 1e6,
            _ring?.Underruns ?? 0, _ring?.Overruns ?? 0, _latencyMs);
    }
}

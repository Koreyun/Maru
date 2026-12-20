using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Core.Design;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;

namespace Couch.Platform.Windows.Sound;

/// <summary>
/// Plays the mixer's sound through winmm waveOut on the default sound device (WAVE_MAPPER).
/// Windows moves a WAVE_MAPPER stream to the new default device by itself (stream routing), and
/// the device is opened only while there is something to play: it opens on the first sound and
/// closes after SoundMix.IdleClose of silence, so every burst starts on whatever the default is
/// then (the TV in couch mode). 16-bit stereo at SoundSynth.SampleRate, in SoundMix.BufferCount
/// buffers of SoundMix.BufferLength. Never changes the device, its volume or any Windows level.
///
/// Every open and close is logged through <see cref="Log"/> (state before, action, state after).
/// </summary>
[SupportedOSPlatform("windows5.0")]
public sealed class WaveOutAudioOutput : IAudioOutput
{
    private readonly object _gate = new();
    private readonly Action<string> _log;
    private Thread? _thread;
    private volatile bool _disposed;
    private IAudioSource? _source;
    private readonly OutputOpenRule _open = new(); // under _gate
    private static TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public WaveOutAudioOutput(Action<string>? log = null) => _log = log ?? (_ => { });

    /// <summary>Raised (on the sound thread) when the device cannot be opened, with the reason.</summary>
    public event Action<string>? Failed;

    public Action<string> Log => _log;

    public bool IsOpen { get { lock (_gate) return _thread is not null; } }

    private volatile bool _held;

    /// <summary>
    /// Lets go of the device and stays shut while held (sounds asked for meanwhile are dropped):
    /// surround holds the TV's device for itself in exclusive mode, which an open stream here
    /// would block.
    /// </summary>
    public void Hold(bool held)
    {
        Thread? t;
        lock (_gate)
        {
            if (_held == held) return;
            _held = held;
            t = _thread;
        }
        _log(held ? "sound: interface sounds step aside (surround holds the TV's device)" : "sound: interface sounds back");
        if (held) t?.Join(TimeSpan.FromSeconds(1));
    }

    public void EnsureRunning(IAudioSource source)
    {
        lock (_gate)
        {
            if (_disposed || _open.GivenUp) return;
            _source = source;
            if (_held) return;
            if (_thread is not null) return;
            if (!_open.MayOpen(Now)) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "couch-sound", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    public void Dispose()
    {
        Thread? t;
        lock (_gate)
        {
            _disposed = true;
            t = _thread;
        }
        t?.Join(TimeSpan.FromSeconds(1));
    }

    private unsafe void Run()
    {
        int frames = SoundMix.Frames(SoundMix.BufferLength);
        int samples = frames * SoundMix.Channels;
        var mix = new float[samples];
        var idle = new OutputIdleTimer(SoundMix.IdleClose);
        using var wake = new AutoResetEvent(false);
        HWAVEOUT device = default;
        var headers = new WAVEHDR*[SoundMix.BufferCount];
        bool opened = false;
        try
        {
            var format = new WAVEFORMATEX
            {
                wFormatTag = (ushort)PInvoke.WAVE_FORMAT_PCM,
                nChannels = SoundMix.Channels,
                nSamplesPerSec = SoundSynth.SampleRate,
                wBitsPerSample = 16,
                nBlockAlign = SoundMix.Channels * 2,
                nAvgBytesPerSec = (uint)(SoundSynth.SampleRate * SoundMix.Channels * 2),
            };
            uint result = PInvoke.waveOutOpen(&device, PInvoke.WAVE_MAPPER, &format,
                (nuint)wake.SafeWaitHandle.DangerousGetHandle(), 0, MIDI_WAVE_OPEN_TYPE.CALLBACK_EVENT);
            if (result != 0)
            {
                bool givenUp;
                lock (_gate) givenUp = _open.Failed(Now);
                string reason = $"sound: waveOutOpen on the default device failed (MMRESULT {result}); " +
                    (givenUp ? "interface sounds are off" : "another program has it for now; this sound is dropped and the next one tries again");
                _log(reason);
                if (givenUp) Failed?.Invoke(reason);
                return;
            }
            opened = true;
            lock (_gate) _open.Opened();
            _log($"sound: device closed -> opened the default device (waveOut, {SoundSynth.SampleRate} Hz stereo, {SoundMix.BufferCount} x {SoundMix.BufferLength.TotalMilliseconds:0} ms) -> open");

            for (int i = 0; i < headers.Length; i++)
            {
                var h = (WAVEHDR*)NativeMemory.AllocZeroed((nuint)sizeof(WAVEHDR));
                h->lpData = new PSTR((byte*)NativeMemory.AllocZeroed((nuint)(samples * sizeof(short))));
                h->dwBufferLength = (uint)(samples * sizeof(short));
                PInvoke.waveOutPrepareHeader(device, h, (uint)sizeof(WAVEHDR));
                headers[i] = h;
                Fill(h, mix, idle);
                PInvoke.waveOutWrite(device, h, (uint)sizeof(WAVEHDR));
            }

            bool stop = false;
            while (!stop)
            {
                wake.WaitOne(50);
                for (int i = 0; i < headers.Length && !stop; i++)
                {
                    var h = headers[i];
                    if ((h->dwFlags & PInvoke.WHDR_DONE) == 0) continue;
                    if (Fill(h, mix, idle) || _disposed || _held)
                    {
                        lock (_gate)
                        {
                            // Quiet long enough. A sound that arrived just now keeps it open;
                            // after this, EnsureRunning starts a new thread instead.
                            if (!_disposed && !_held && _source is { } s && s.Read(mix))
                            {
                                SoundMix.ToPcm16(mix, new Span<short>(h->lpData.Value, mix.Length));
                                idle.Reset();
                            }
                            else
                            {
                                if (_thread == Thread.CurrentThread) _thread = null;
                                stop = true;
                                continue;
                            }
                        }
                    }
                    PInvoke.waveOutWrite(device, h, (uint)sizeof(WAVEHDR));
                }
            }
        }
        catch (Exception ex)
        {
            _log($"sound: the sound thread stopped: {ex.Message}");
        }
        finally
        {
            if (opened)
            {
                PInvoke.waveOutReset(device);
                foreach (var h in headers)
                {
                    if (h is null) continue;
                    PInvoke.waveOutUnprepareHeader(device, h, (uint)sizeof(WAVEHDR));
                    NativeMemory.Free(h->lpData.Value);
                    NativeMemory.Free(h);
                }
                PInvoke.waveOutClose(device);
                _log("sound: device open -> closed it after a quiet spell -> closed");
            }
            lock (_gate) if (_thread == Thread.CurrentThread) _thread = null;
        }
    }

    /// <summary>Mixes the next buffer into the header. True when the output has been quiet long enough to close.</summary>
    private unsafe bool Fill(WAVEHDR* h, float[] mix, OutputIdleTimer idle)
    {
        IAudioSource? source;
        lock (_gate) source = _source;
        bool active = source?.Read(mix) ?? false;
        if (!active && source is null) Array.Clear(mix);
        SoundMix.ToPcm16(mix, new Span<short>(h->lpData.Value, mix.Length));
        return idle.Update(active, mix.Length / SoundMix.Channels);
    }
}

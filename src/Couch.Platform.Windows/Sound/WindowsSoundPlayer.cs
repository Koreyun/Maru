using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Core.Design;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;

namespace Couch.Platform.Windows.Sound;

/// <summary>
/// Plays the design system's sound set through winmm PlaySound, from WAV bytes made in code
/// (Core SoundSynth). Each sound is built once and kept in unmanaged memory for the life of the
/// process, because PlaySound reads it asynchronously.
///
/// Limits, on purpose for now: PlaySound plays one sound at a time, so an interface sound stops
/// the ambient tone; and there is no fade (the agent's loading screen fades its own tone with
/// waveOutSetVolume). It never changes the sound device or any volume.
/// </summary>
[SupportedOSPlatform("windows5.0")]
public sealed class WindowsSoundPlayer : ISoundPlayer
{
    private static readonly Lazy<nint>[] Ui = Enum.GetValues<UiSound>()
        .Select(s => new Lazy<nint>(() => Pin(SoundSynth.ToWav(SoundSynth.Render(s), 1))))
        .ToArray();
    private static readonly Lazy<nint> Ambient = new(() => Pin(SoundSynth.ToWav(SoundSynth.RenderAmbient(), 2)));

    private bool _ambientOn;

    public void Play(UiSound sound)
    {
        _ambientOn = false;
        PlayMemory(Ui[(int)sound].Value, SND_FLAGS.SND_ASYNC);
    }

    public void StartAmbient()
    {
        if (_ambientOn) return;
        _ambientOn = true;
        PlayMemory(Ambient.Value, SND_FLAGS.SND_ASYNC | SND_FLAGS.SND_LOOP);
    }

    public void StopAmbient()
    {
        if (!_ambientOn) return;
        _ambientOn = false;
        PInvoke.PlaySound(default(PCWSTR), HMODULE.Null, 0);
    }

    private static unsafe void PlayMemory(nint wav, SND_FLAGS flags) =>
        PInvoke.PlaySound(new PCWSTR((char*)wav), HMODULE.Null, flags | SND_FLAGS.SND_MEMORY | SND_FLAGS.SND_NODEFAULT);

    private static nint Pin(byte[] bytes)
    {
        nint p = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, p, bytes.Length);
        return p;
    }
}

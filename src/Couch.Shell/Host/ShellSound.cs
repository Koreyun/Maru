using System;
using System.Linq;
using Couch.Core.Audio;
using Couch.Core.Logging;
using Couch.Core.Video;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>
/// What the shell reads of this PC's sound and picture for the player and the volume buttons,
/// read only: the sound device Windows plays to (never changed here), the graphics card (DXGI)
/// and whether the screens in use are in HDR. Nothing is read on other systems.
/// </summary>
public static class ShellSound
{
    private static readonly Lazy<GpuInfo?> Card = new(() =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) ? Couch.Platform.Windows.Displays.DxgiAdapters.Primary() : null);

    /// <summary>The sound device in use, or null (logged) when it cannot be read.</summary>
    public static SoundOutput? Output(ILogger log)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return null;
        try { return SoundOutputs.Current(new Couch.Platform.Windows.Audio.WindowsAudio()); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Warn($"sound: the sound device in use could not be read ({ex.Message})");
            return null;
        }
    }

    /// <summary>The graphics card the player draws on (read once), logged the first time.</summary>
    public static GpuInfo? Gpu(ILogger log)
    {
        bool first = !Card.IsValueCreated;
        var gpu = Card.Value;
        if (first) log.Line($"rtx video: graphics card {gpu?.ToString() ?? "unknown"}{(gpu?.IsNvidiaRtx == true ? " (NVIDIA RTX)" : "")}");
        return gpu;
    }

    /// <summary>Every screen in use has Windows HDR on (RtxVideo.ScreensInHdr); read now, logged.</summary>
    public static bool ScreensInHdr(ILogger log)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return false;
        var screens = new Couch.Platform.Windows.Displays.WindowsHdr().Read();
        bool hdr = RtxVideo.ScreensInHdr(screens);
        log.Line($"rtx video: screens in use: {string.Join("; ", screens.Select(s => $"{(s.Description.Length > 0 ? s.Description : "screen " + s.TargetId)} HDR {(s.Enabled ? "on" : "off")}"))}; in HDR: {(hdr ? "yes" : "no")}");
        return hdr;
    }
}

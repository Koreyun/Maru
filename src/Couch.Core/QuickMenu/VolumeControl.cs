using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.QuickMenu;

/// <summary>
/// The quick menu's volume buttons. Each press logs the level before, what was done and the
/// level after (the rule for every hardware action). Turning up while muted unmutes, as the
/// volume keys on a keyboard do.
/// </summary>
public sealed class VolumeControl(ISystemVolume volume, ILogger log)
{
    /// <summary>One press: 5 % (20 presses from silent to full).</summary>
    public const float Step = 0.05f;

    public VolumeLevel? Read()
    {
        try { return volume.Read(); }
        catch (Exception ex) { log.Warn("volume: could not read: " + ex.Message); return null; }
    }

    public VolumeLevel? Up() => Change("up", v =>
    {
        if (v.Muted) volume.SetMuted(false);
        volume.SetLevel(Snap(v.Scalar + Step));
    });

    public VolumeLevel? Down() => Change("down", v => volume.SetLevel(Snap(v.Scalar - Step)));

    public VolumeLevel? ToggleMute() => Change("mute", v => volume.SetMuted(!v.Muted));

    /// <summary>Rounds to the step grid (so 37 % goes up to 40 %, then 45 %), within 0..1.</summary>
    public static float Snap(float scalar) => Math.Clamp(MathF.Round(scalar / Step) * Step, 0f, 1f);

    private VolumeLevel? Change(string what, Action<VolumeLevel> act)
    {
        var before = Read();
        if (before is not { } b)
        {
            log.Line($"volume: {what}: no playback device; nothing done");
            return null;
        }
        try { act(b); }
        catch (Exception ex)
        {
            log.Warn($"volume: {what} failed at {b}: {ex.Message}");
            return before;
        }
        var after = Read();
        log.Line($"volume: before {b} -> {what} -> after {(after is { } a ? a.ToString() : "unknown")}");
        return after;
    }
}

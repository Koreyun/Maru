using Couch.Core.Logging;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Core.Session;

/// <summary>
/// Set-Audio from the prototype, with the AudioDeviceCmdlets module replaced by IAudio,
/// plus two things the prototype got wrong:
///  - Windows moves the communications role to the TV by itself, so it is saved and put
///    back explicitly instead of relying on Windows falling back.
///  - A session that starts while the TV's device is already the default must not record it
///    as the desk device (the prototype did, and then failed to restore it); the last desk
///    device seen is kept instead, falling back to the DeskAudioDevice setting.
/// </summary>
public sealed class AudioSwitcher(IAudio audio, IClock clock, ILogger log)
{
    public string CurrentId()
    {
        try { return audio.DefaultPlaybackId() ?? ""; }
        catch { return ""; }
    }

    /// <summary>
    /// Records the desk's sound devices in the state before the screens change: the default
    /// and the communications device, each guarded against the couch device.
    /// </summary>
    public void RememberDesk(CouchState s, CouchSettings settings)
    {
        IReadOnlyList<AudioDevice> devices;
        string main, comms;
        try
        {
            devices = audio.PlaybackDevices();
            main = audio.DefaultPlaybackId() ?? "";
            comms = audio.DefaultCommunicationsId() ?? "";
        }
        catch (Exception ex)
        {
            log.Line("audio error: " + ex.Message);
            // The last desk devices known, as for a device reported empty (Pick); none is known: left alone.
            s.SavedAudioId = s.LastDeskAudioId;
            s.SavedCommsAudioId = s.LastDeskCommsAudioId;
            return;
        }

        s.SavedAudioId = Pick(main, s.LastDeskAudioId, "device", devices, settings);
        s.SavedCommsAudioId = Pick(comms, s.LastDeskCommsAudioId, "communications device", devices, settings);
        if (s.SavedAudioId.Length > 0) s.LastDeskAudioId = s.SavedAudioId;
        if (s.SavedCommsAudioId.Length > 0) s.LastDeskCommsAudioId = s.SavedCommsAudioId;
        // Which devices, by name: on 2026-12-01 the one put back was gone ("No enabled AudioDevice
        // found with that ID") and nothing said which it had been.
        log.Line($"audio: desk sound remembered: {Named(s.SavedAudioId, devices)}; communications: {Named(s.SavedCommsAudioId, devices)}");
    }

    private static string Named(string id, IReadOnlyList<AudioDevice> devices) =>
        id.Length == 0 ? "none (left as it is on leaving)"
        : devices.FirstOrDefault(d => d.Id == id)?.Name is { Length: > 0 } name ? name
        : "a device not connected now";

    private string Pick(string current, string lastKnown, string what, IReadOnlyList<AudioDevice> devices, CouchSettings settings)
    {
        if (current.Length == 0) return lastKnown;
        string name = devices.FirstOrDefault(d => d.Id == current)?.Name ?? "";
        bool isCouch = settings.CouchAudioDevice.Length > 0 && name.Contains(settings.CouchAudioDevice, StringComparison.OrdinalIgnoreCase);
        if (!isCouch) return current;

        if (lastKnown.Length > 0)
        {
            log.Line($"audio: the couch device is already the default {what}; will restore the last desk {what} instead");
            return lastKnown;
        }
        var desk = settings.DeskAudioDevice.Length > 0
            ? devices.FirstOrDefault(d => d.Name.Contains(settings.DeskAudioDevice, StringComparison.OrdinalIgnoreCase))
            : null;
        if (desk is not null)
        {
            log.Line($"audio: the couch device is already the default {what}; will restore {desk.Name} (DeskAudioDevice)");
            return desk.Id;
        }
        log.Line($"audio: the couch device is already the default {what} and no desk device is known; it will not be changed on leaving (set DeskAudioDevice)");
        return "";
    }

    /// <summary>
    /// Switches to the first playback device whose name contains <paramref name="namePart"/>.
    /// The TV's audio device only appears once the TV is an active display, so it retries
    /// every 2 s for up to <paramref name="waitSeconds"/>.
    /// </summary>
    /// <param name="settleSeconds">
    /// Workaround (CouchAudioSettleSeconds; 0 = off): stop waiting once the list of sound devices
    /// has not changed for this long. Enter waits for this before the loading screen goes, and a
    /// name that matches nothing (CouchAudioDevice "HISENSe" with an LG TV, every session since
    /// 2026-12-01) held the loading screen over a ready Maru for the whole 15 s. The TV's own
    /// device came 1 to 4 s after the screens switched (November's logs).
    /// </param>
    public void SwitchTo(string namePart, int waitSeconds, int settleSeconds = 0)
    {
        try
        {
            AudioDevice? dev;
            IReadOnlyList<AudioDevice> devices;
            var start = clock.UtcNow;
            var deadline = start.AddSeconds(waitSeconds);
            string? seen = null;
            var changedAt = start;
            bool settled = false;
            while (true)
            {
                devices = audio.PlaybackDevices();
                dev = devices.FirstOrDefault(d => d.Name.Contains(namePart, StringComparison.OrdinalIgnoreCase));
                if (dev is not null || clock.UtcNow >= deadline) break;
                string ids = string.Join("|", devices.Select(d => d.Id).Order(StringComparer.Ordinal));
                if (ids != seen)
                {
                    if (seen is not null) changedAt = clock.UtcNow;
                    seen = ids;
                }
                else if (settleSeconds > 0 && clock.UtcNow - changedAt >= TimeSpan.FromSeconds(settleSeconds))
                {
                    settled = true;
                    break;
                }
                clock.Sleep(TimeSpan.FromSeconds(2));
            }

            if (dev is not null)
            {
                audio.SetDefault(dev.Id);
                log.Line($"audio -> {dev.Name}");
            }
            else
            {
                // Which names there are, so a setting that matches none can be put right.
                string names = devices.Count == 0 ? "none" : string.Join(", ", devices.Select(d => d.Name));
                log.Line($"audio: no playback device matching '{namePart}'" +
                         (settled ? $" (the sound devices had not changed for {settleSeconds} s, so not waiting {waitSeconds} s: CouchAudioSettleSeconds)" : "") +
                         $"; there are: {names}");
            }
        }
        catch (Exception ex) { log.Line("audio error: " + ex.Message); }
    }

    /// <summary>
    /// Puts the desk's default device back. Workaround (DeskAudioWaitSeconds): a desk monitor's HDMI
    /// sound appears a few seconds after its screen (2026-11-19: "No enabled AudioDevice found with
    /// that ID" right after leaving), so a device not there yet is tried again every second.
    /// </summary>
    public void Restore(string id, int waitSeconds = 0) => PutBack(id, waitSeconds, "device", audio.SetDefault, "audio error");

    public void RestoreCommunications(string id, int waitSeconds = 0) =>
        PutBack(id, waitSeconds, "communications device", audio.SetDefaultCommunications, "audio error (communications)");

    private void PutBack(string id, int waitSeconds, string what, Action<string> set, string errorPrefix)
    {
        var start = clock.UtcNow;
        var deadline = start.AddSeconds(Math.Max(0, waitSeconds));
        int tries = 0;
        while (true)
        {
            tries++;
            try
            {
                set(id);
                double waited = (clock.UtcNow - start).TotalSeconds;
                log.Line(tries == 1 ? $"audio: restored previous {what}" : $"audio: restored previous {what} after {waited:0} s (it was not there yet; DeskAudioWaitSeconds)");
                return;
            }
            catch (Exception ex)
            {
                bool notThereYet = ex is InvalidOperationException && !DevicePresent(id);
                if (!notThereYet || clock.UtcNow >= deadline)
                {
                    // The prototype's line as it was; the wait on a line of its own.
                    log.Line($"{errorPrefix}: {ex.Message}");
                    if (notThereYet && waitSeconds > 0) log.Line($"audio: the previous {what} did not come back within {waitSeconds} s (DeskAudioWaitSeconds)");
                    return;
                }
                clock.Sleep(TimeSpan.FromSeconds(1));
            }
        }
    }

    private bool DevicePresent(string id)
    {
        try { return audio.PlaybackDevices().Any(d => d.Id == id); }
        catch { return false; }
    }
}

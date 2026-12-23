using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Platform.Windows.Audio;
using Couch.Platform.Windows.Displays;
using Couch.Platform.Windows.Input;
using Couch.Tv;
using Couch.Tv.Adb;
using Couch.Tv.AndroidTv;
using Serilog;

namespace Couch.Agent;

/// <summary>
/// The read-only self-checks. Each one only
/// reads, prints, and logs what it printed. None of them changes anything or talks to the TV.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class Checks(CouchSettings settings, ILogger log)
{
    private void Out(string line)
    {
        Console.WriteLine(line);
        if (line.Trim().Length > 0) log.Line("check: " + line.Trim());
    }

    public int Hdr()
    {
        Out("HDR per screen in use (read only):");
        var screens = new WindowsHdr().Read();
        if (screens.Count == 0) Out("  no screens could be read");
        foreach (var s in screens)
            Out($"  screen {s.TargetId,-8} {(s.Description.Length > 0 ? s.Description : "(no name)"),-24} HDR supported: {Yes(s.Supported),-4} HDR on: {Yes(s.Enabled)}");
        Out($"RefreshHdrOnReturn = {settings.RefreshHdrOnReturn} (switch HDR off and on again on these screens when returning to the desk)");
        return 0;
    }

    public int Audio()
    {
        var audio = new WindowsAudio();
        string current = audio.DefaultPlaybackId() ?? "";
        Out("Playback devices that are on (read only; * = default):");
        foreach (var d in audio.PlaybackDevices())
        {
            bool couch = settings.CouchAudioDevice.Length > 0 && d.Name.Contains(settings.CouchAudioDevice, StringComparison.OrdinalIgnoreCase);
            Out($"  {(d.Id == current ? "*" : " ")} {d.Name}{(couch ? "   <- couch device" : "")}");
            Out($"      {d.Id}");
        }
        var names = audio.PlaybackDevices().ToDictionary(d => d.Id, d => d.Name);
        string Name(string? id) => id is null ? "(none)" : names.GetValueOrDefault(id, id);
        Out($"Default by role: console = {Name(audio.DefaultId(0))}; multimedia = {Name(audio.DefaultId(1))}; communications = {Name(audio.DefaultId(2))}");
        Out($"CouchAudioDevice = '{settings.CouchAudioDevice}' (the TV's device only appears while the TV is a display)");
        return 0;
    }

    /// <summary>The desk windows as couch mode would remember them, with titles.</summary>
    public int Windows()
    {
        var lines = new Couch.Platform.Windows.Desktop.WindowsDesktop().SaveWindows();
        Out($"Desk windows couch mode would remember (read only), front-most first: {lines.Count}");
        foreach (var l in lines)
        {
            string title = "";
            if (WindowLine.TryParse(l, out var w))
            {
                try
                {
                    var p = System.Diagnostics.Process.GetProcesses().FirstOrDefault(x => x.MainWindowHandle == (nint)w.Handle);
                    title = p is null ? "" : $"  {p.ProcessName}: {p.MainWindowTitle}";
                }
                catch { }
            }
            Out("  " + l + title);
        }
        Out($"  window animations (min/max): {new Couch.Platform.Windows.Desktop.WindowsDesktop().GetMinAnimate()}");
        return 0;
    }

    public int Controller()
    {
        var c = new WindowsController();
        int mask = c.ConnectedMask();
        Out("Controllers (read only):");
        Out($"  XInput slots connected: {(mask == 0 ? "none" : string.Join(", ", Enumerable.Range(0, 4).Where(i => (mask & (1 << i)) != 0)))}");
        var others = RawInputPads.Connected();
        Out($"  PlayStation and Switch: {(others.Count == 0 ? "none" : string.Join(", ", others.Select(p => Couch.Core.Input.PadFamilies.NameOf(Couch.Core.Input.PadFamilies.FromVendor(p.Vendor) ?? Couch.Core.Input.PadFamily.Xbox, p.Product))))}");
        Out($"  ControllerHardwareId = '{settings.ControllerHardwareId}'");
        if (settings.ControllerHardwareId.Length > 0)
        {
            var matches = WindowsController.HidDevices()
                .Where(d => d.InstanceId.Contains(settings.ControllerHardwareId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0) Out("  no present HID device matches it");
            foreach (var d in matches) Out($"  {(d.Working ? "working" : "not working")}: {d.InstanceId}");
        }
        Out($"  couch controller on: {Yes(ControllerRules.CouchControllerOn(settings, c))}");
        return 0;
    }

    /// <summary>
    /// Every pad Windows sees, read only: XInput's slots and Windows.Gaming.Input's list (which
    /// has PlayStation and Switch pads), each with its family, connection and battery, and the
    /// merged list with player numbers as the shell shows it. Nothing is written to a pad.
    /// </summary>
    public int Pads()
    {
        Out("Pads (read only: nothing is written to a pad):");
        var xinput = new XInputPads();
        using var gaming = new GamingInputPads();
        IReadOnlyList<Couch.Core.Input.PadInfo> x = [], g = [];
        // Windows fills Windows.Gaming.Input's list a moment after it is first asked.
        for (int i = 0; i < 8; i++)
        {
            x = xinput.ReadPads();
            try { g = gaming.ReadPads(); }
            catch (Exception ex) { Out($"  Windows.Gaming.Input could not be read: {ex.Message}"); break; }
            if (g.Count >= x.Count && i >= 2) break;
            Thread.Sleep(250);
        }
        Out($"  XInput: {(x.Count == 0 ? "none" : "")}");
        foreach (var p in x) Out("    " + p.Describe());
        Out($"  Windows.Gaming.Input: {(g.Count == 0 ? "none" : "")}");
        foreach (var p in g) Out("    " + p.Describe());
        var merged = new Couch.Core.Input.PadRoster().Merge(x, g);
        Out($"  as the shell shows them: {(merged.Count == 0 ? "none" : "")}");
        foreach (var p in merged) Out($"    player {p.Player}: {p.Name}, {p.Family}, {p.Link}, {Couch.Core.Input.PadBatteryRules.Words(p)}{(p.ShowsBattery ? "" : " (no battery icon)")}");
        return 0;
    }

    public int Idle()
    {
        var idle = new WindowsIdle();
        int threshold = ControllerRules.IdleThreshold(settings, idle);
        int now = idle.IdleSeconds();
        int? off = idle.ScreenOffSeconds();
        Out("Keyboard and mouse (read only):");
        Out($"  idle for: {now} s");
        Out($"  screens turn off after (mains): {(off is null ? "unknown" : off == 0 ? "never" : off + " s")}");
        Out($"  desk counts as idle after: {threshold} s (CouchIdleSeconds = {settings.CouchIdleSeconds})");
        Out($"  a controller switched on now would {(now >= threshold ? "start couch mode" : "be ignored (desk in use)")}");
        return 0;
    }

    /// <summary>Reads the address and pings it. Nothing is sent to the TV's adb service.</summary>
    public int Tv(TvAddressStore address, IAdbTransport adb, ITvDriver driver, Couch.Tv.WebOs.WebOsPairingStore? webOs = null)
    {
        if (driver is Couch.Tv.WebOs.WebOsTv && webOs is not null) return WebOsTv(webOs, driver);
        var (addr, source) = address.Read();
        Out("TV (read only; nothing is sent to the TV):");
        Out($"  TvControl = {settings.TvControl}, HDMI {settings.TvHdmiPort}, on exit: {settings.TvOnExit}, resend input from standby: {settings.TvResendInputFromStandby}");
        Out($"  address: {(addr.Length > 0 ? $"{addr}  (from {source})" : "not set up (maru-agent tv setup --address <ip> --live)")}");
        Out($"  driver: {driver.Name} (TvBrand = {settings.TvBrand}): {driver.Probe().Summary}");
        Out($"  adb client: {adb.Name} (TvAdbClient = {settings.TvAdbClient}): {adb.Location}");
        if (addr.Length > 0)
        {
            string host = addr.Split(':')[0];
            try
            {
                using var ping = new Ping();
                var reply = ping.Send(host, 1500);
                Out($"  ping {host}: {(reply.Status == IPStatus.Success ? $"answers in {reply.RoundtripTime} ms" : reply.Status.ToString())}");
            }
            catch (Exception ex) { Out($"  ping {host}: failed ({ex.Message})"); }
        }
        Out("  wake command it would send:");
        Out("    " + AndroidTvCommands.WakeAndShowPc(settings));
        return 0;
    }

    /// <summary>The LG's pairing file and a ping. Nothing is sent to the TV's WebSocket.</summary>
    private int WebOsTv(Couch.Tv.WebOs.WebOsPairingStore store, ITvDriver driver)
    {
        Out("TV (read only; nothing is sent to the TV):");
        Out($"  TvControl = {settings.TvControl}, input {settings.TvWebOsInputId}, on exit: {settings.TvOnExit}, wake time: {settings.TvWebOsWakeSeconds} s, resend input from standby: {settings.TvResendInputFromStandby}");
        Out($"  driver: {driver.Name} (TvBrand = {settings.TvBrand}): {driver.Probe().Summary}");
        var p = store.Read();
        Out($"  pairing: {(p is null ? $"{store.File} missing (maru-agent tv setup --from <folder>)" : $"{store.File} (key saved, not shown)")}");
        if (p is not null)
        {
            try
            {
                using var ping = new Ping();
                var reply = ping.Send(p.Address, 1500);
                Out($"  ping {p.Address}: {(reply.Status == IPStatus.Success ? $"answers in {reply.RoundtripTime} ms" : reply.Status + " (off or in standby?)")}");
            }
            catch (Exception ex) { Out($"  ping {p.Address}: failed ({ex.Message})"); }
        }
        Out("  on couch mode it would: Wake-on-LAN to the MAC, connect to wss://<tv>:3001, register with the key,");
        Out($"    then {Couch.Tv.WebOs.WebOsProtocol.SwitchInput} {{\"inputId\": \"{settings.TvWebOsInputId}\"}}");
        return 0;
    }

    private static string Yes(bool b) => b ? "yes" : "no";
}

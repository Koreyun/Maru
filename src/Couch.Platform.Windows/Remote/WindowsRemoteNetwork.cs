using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Couch.Core.Logging;
using Couch.Core.Remote;
using Serilog;

namespace Couch.Platform.Windows.Remote;

/// <summary>
/// The phone remote's view of this PC's network (read only), and the one step that changes
/// Windows: <see cref="Change"/>, which asks, with an administrator prompt, for the port's HTTP
/// address reservation and a Windows Firewall rule for private networks (RemoteNetwork.AllowCommands).
/// It is called only when the person turns Phone remote on or off in Settings, or changes its
/// port; never by a test, a test copy or anything else. Each run is logged
/// with what was asked and how it ended.
/// </summary>
public static class WindowsRemoteNetwork
{
    /// <summary>The adapters as RemoteNetwork.PickAddress wants them.</summary>
    public static IReadOnlyList<NetworkAdapter> Adapters()
    {
        var list = new List<NetworkAdapter>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                IPInterfaceProperties props;
                try { props = nic.GetIPProperties(); }
                catch (NetworkInformationException) { continue; }
                bool physical = nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet
                    && !nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                    && !nic.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                    && !nic.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase);
                bool gateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                list.Add(new NetworkAdapter(nic.Name, nic.OperationalStatus == OperationalStatus.Up, physical, gateway,
                    props.UnicastAddresses.Select(u => u.Address).ToList()));
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    /// <summary>Every IPv4 address this PC has now (the remote accepts requests naming one of them).</summary>
    public static IReadOnlyCollection<IPAddress> OwnAddresses() =>
        Adapters().Where(a => a.Up).SelectMany(a => a.Addresses).Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToHashSet();

    /// <summary>The page's address on the home network now, or null with no network.</summary>
    public static string? PageUrl(int port) => RemoteNetwork.PickAddress(Adapters()) is { } ip ? RemoteNetwork.PageUrl(ip, port) : null;

    /// <summary>
    /// Asks Windows (one administrator prompt) to give the reservation and the firewall rule for
    /// <paramref name="allow"/> and take back those for <paramref name="remove"/>. Returns true when
    /// the commands ran and the last ended well; false when the prompt was declined or it failed
    /// (logged). Only Settings' Phone remote switch and port call this.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static bool Change(int? remove, int? allow, ILogger log) =>
        RunElevated(RemoteNetwork.ChangeCommandLine(remove, allow, Environment.UserDomainName + "\\" + Environment.UserName),
            allow is null ? "turning the phone remote off" : remove is null ? "turning the phone remote on" : "moving the phone remote to another port", log);

    /// <summary>The Ondol link's port: the same two permissions, under their own rule name (one administrator prompt).</summary>
    [SupportedOSPlatform("windows")]
    public static bool AllowLink(int port, ILogger log) =>
        // As the phone remote's: a reservation already there must not stop the rule, and the rule is made anew.
        RunElevated(RemoteNetwork.ChangeCommandLine(null, port, Environment.UserDomainName + "\\" + Environment.UserName, RemoteNetwork.LinkRuleName),
            "allowing the TV home screen link", log);

    [SupportedOSPlatform("windows")]
    private static bool RunElevated(string line, string why, ILogger log)
    {
        // One prompt for all of them: cmd runs each netsh in turn.
        log.Line($"remote: {why}: asking Windows (administrator prompt) to run: {line[3..]}");
        try
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", line)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p is null) { log.Warn($"remote: {why}: Windows did not start the commands"); return false; }
            if (!p.WaitForExit(TimeSpan.FromSeconds(60))) { log.Warn($"remote: {why}: the commands did not finish in 60 s"); return false; }
            bool ok = p.ExitCode == 0;
            log.Line($"remote: {why}: the commands ended with code {p.ExitCode}{(ok ? "" : " (an earlier reservation or rule may already be there; see netsh)")}");
            return ok;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // 1223: the person chose No at the prompt.
            log.Warn($"remote: {why}: {(ex.NativeErrorCode == 1223 ? "the administrator prompt was declined" : ex.Message)}; nothing changed");
            return false;
        }
    }
}

using System.Net;
using System.Net.Sockets;

namespace Couch.Core.Remote;

/// <summary>One network adapter as the remote needs to see it (Platform reads the real ones).</summary>
/// <param name="Name">The adapter's name, for the log.</param>
/// <param name="Up">It is connected.</param>
/// <param name="Physical">Ethernet or Wi-Fi (not a VPN, a virtual switch or loopback).</param>
/// <param name="HasGateway">It has a default gateway: the home network, not a host-only link.</param>
/// <param name="Addresses">Its unicast addresses.</param>
public sealed record NetworkAdapter(string Name, bool Up, bool Physical, bool HasGateway, IReadOnlyList<IPAddress> Addresses);

/// <summary>
/// Where the phone remote listens and who may talk to it. It
/// serves plain HTTP on the home network only: a token in a cookie, never anything online.
/// </summary>
public static class RemoteNetwork
{
    /// <summary>The port when none is set (setting PhoneRemotePort).</summary>
    public const int DefaultPort = 8765;

    /// <summary>The name of the Windows Firewall rule turning the remote on adds (and turning it off removes).</summary>
    public const string FirewallRuleName = "Maru phone remote";

    /// <summary>
    /// The address the phone should open: the first private IPv4 address of a connected
    /// Ethernet or Wi-Fi adapter with a gateway (the home network), else of any connected
    /// physical adapter; null when there is none (no network: the remote cannot be reached).
    /// </summary>
    public static IPAddress? PickAddress(IEnumerable<NetworkAdapter> adapters)
    {
        var usable = adapters.Where(a => a.Up && a.Physical).ToList();
        foreach (var pass in new[] { usable.Where(a => a.HasGateway), usable })
            foreach (var a in pass)
                if (a.Addresses.FirstOrDefault(IsPrivateV4) is { } ip) return ip;
        return null;
    }

    /// <summary>10/8, 172.16/12, 192.168/16 (RFC 1918): addresses only a home or office network uses.</summary>
    public static bool IsPrivateV4(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    /// <summary>The page's address for the QR code: "http://192.168.1.20:8765/".</summary>
    public static string PageUrl(IPAddress ip, int port) => $"http://{ip}:{port}/";

    /// <summary>
    /// Whether a request's Host header names this PC: an IP address the PC has (or loopback),
    /// with the remote's port. Any other name is refused, so a web page elsewhere that points
    /// its own domain name at this PC (DNS rebinding) cannot talk to the remote.
    /// </summary>
    public static bool IsOwnHost(string? host, int port, IReadOnlyCollection<IPAddress> ownAddresses)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        string h = host.Trim();
        int colon = h.LastIndexOf(':');
        if (colon <= 0 || h.EndsWith(']')) return false; // the port is always written by a browser for a non-80 port
        if (!int.TryParse(h[(colon + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int p) || p != port) return false;
        string name = h[..colon];
        if (!IPAddress.TryParse(name, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
        // Four dotted numbers exactly: IPAddress.Parse also takes "1" or "0x7f.1".
        if (name.Count(c => c == '.') != 3 || name.Any(c => !(char.IsAsciiDigit(c) || c == '.'))) return false;
        return IPAddress.IsLoopback(ip) || ownAddresses.Contains(ip);
    }

    /// <summary>
    /// What turning the remote on asks Windows for, once, with an administrator prompt (the only
    /// two things the remote needs that an ordinary program may not do): the HTTP address
    /// reservation that lets Maru's user listen on the port without being an administrator, and
    /// an inbound rule for the port on private networks only (never public Wi-Fi).
    /// Each entry is one netsh command line.
    /// </summary>
    public static IReadOnlyList<string> AllowCommands(int port, string user, string rule = FirewallRuleName) =>
    [
        $"http add urlacl url=http://+:{port}/ user=\"{user}\"",
        $"advfirewall firewall add rule name=\"{rule}\" dir=in action=allow protocol=TCP localport={port} profile=private",
    ];

    /// <summary>What turning it off asks to undo (the reservation and the rule).</summary>
    public static IReadOnlyList<string> RemoveCommands(int port, string rule = FirewallRuleName) =>
    [
        $"http delete urlacl url=http://+:{port}/",
        $"advfirewall firewall delete rule name=\"{rule}\"",
    ];

    /// <summary>The TV home screen link's own firewall rule (the same two permissions as the remote, for its port).</summary>
    public const string LinkRuleName = "Maru TV home screen link";

    /// <summary>
    /// The one command line for the administrator prompt. What is undone first may be gone already,
    /// and a reservation given before is still there: neither stops the rest. The rule is made anew,
    /// so turning the remote on twice leaves one. Its exit code is the last command's.
    /// </summary>
    public static string ChangeCommandLine(int? remove, int? allow, string user, string rule = FirewallRuleName)
    {
        var commands = new List<string>();
        if (remove is { } old) commands.AddRange(RemoveCommands(old, rule));
        if (allow is { } port)
        {
            if (remove is null) commands.Add(RemoveCommands(port, rule)[1]);
            commands.AddRange(AllowCommands(port, user, rule));
        }
        return "/c " + string.Join(" & ", commands.Select(c => "netsh " + c));
    }

    /// <summary>A port the remote may use: 1024 to 65535 (below 1024 is for system services).</summary>
    public static bool ValidPort(int port) => port is >= 1024 and <= 65535;
}

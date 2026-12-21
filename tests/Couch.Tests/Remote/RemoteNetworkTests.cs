using System.Net;
using Couch.Core.Remote;

namespace Couch.Tests.Remote;

/// <summary>Where the remote listens and what turning it on asks Windows for (never run here).</summary>
public class RemoteNetworkTests
{
    private static NetworkAdapter A(string name, bool up, bool physical, bool gateway, params string[] ips) =>
        new(name, up, physical, gateway, ips.Select(IPAddress.Parse).ToList());

    [Fact]
    public void The_home_network_address_is_picked_over_virtual_and_host_only_ones()
    {
        var adapters = new[]
        {
            A("vEthernet (WSL)", true, false, false, "172.20.0.1"),
            A("Ethernet 2", true, true, false, "10.0.0.5"),
            A("Wi-Fi", true, true, true, "fe80::1", "192.168.1.20"),
            A("Ethernet", false, true, true, "192.168.1.21"),
        };
        Assert.Equal(IPAddress.Parse("192.168.1.20"), RemoteNetwork.PickAddress(adapters));
        Assert.Equal(IPAddress.Parse("10.0.0.5"), RemoteNetwork.PickAddress(adapters.Where(a => a.Name != "Wi-Fi")));
        Assert.Null(RemoteNetwork.PickAddress([A("Wi-Fi", true, true, true, "8.8.8.8"), A("Loopback", true, false, false, "127.0.0.1")]));
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.0.1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    public void Only_private_addresses_count(string ip, bool home) => Assert.Equal(home, RemoteNetwork.IsPrivateV4(IPAddress.Parse(ip)));

    [Fact]
    public void Turning_it_on_asks_for_the_port_and_a_private_network_rule_only()
    {
        var on = RemoteNetwork.AllowCommands(8765, @"PC\noah");
        Assert.Equal(2, on.Count);
        Assert.Equal("http add urlacl url=http://+:8765/ user=\"PC\\noah\"", on[0]);
        Assert.Contains("profile=private", on[1]);
        Assert.Contains("localport=8765", on[1]);
        Assert.Contains("dir=in", on[1]);
        Assert.DoesNotContain("public", on[1]);
        var off = RemoteNetwork.RemoveCommands(8765);
        Assert.Contains("delete urlacl url=http://+:8765/", off[0]);
        Assert.Contains($"delete rule name=\"{RemoteNetwork.FirewallRuleName}\"", off[1]);
    }

    [Fact]
    public void The_page_url_and_ports()
    {
        Assert.Equal("http://192.168.1.20:8765/", RemoteNetwork.PageUrl(IPAddress.Parse("192.168.1.20"), 8765));
        Assert.True(RemoteNetwork.ValidPort(RemoteNetwork.DefaultPort));
        Assert.False(RemoteNetwork.ValidPort(80));
        Assert.False(RemoteNetwork.ValidPort(70000));
    }

    [Fact]
    public void The_remote_is_off_until_turned_on()
    {
        var s = new Couch.Core.Settings.CouchSettings();
        Assert.False(s.PhoneRemote);
        Assert.Equal(RemoteNetwork.DefaultPort, s.PhoneRemotePort);
    }
}

using System.Net;
using System.Net.NetworkInformation;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class LanAddressProviderTests
{
    private static LanInterfaceInfo Nic(string name, OperationalStatus status, NetworkInterfaceType type, params string[] addresses) =>
        new(name, status, type, addresses.Select(IPAddress.Parse).ToList());

    [Fact]
    public void ReturnsOnlyPrivateIPv4_SortedDistinct()
    {
        var provider = new LanAddressProvider(() => new[]
        {
            Nic("eth0", OperationalStatus.Up, NetworkInterfaceType.Ethernet, "192.168.1.20", "fe80::1", "8.8.8.8"),
            Nic("wifi", OperationalStatus.Up, NetworkInterfaceType.Wireless80211, "10.0.0.5", "172.20.1.2", "192.168.1.20"),
        });
        Assert.Equal(new[] { "10.0.0.5", "172.20.1.2", "192.168.1.20" }, provider.GetPrivateIPv4Addresses().Select(a => a.ToString()));
    }

    [Fact]
    public void SkipsDownLoopbackAndTunnelAdapters()
    {
        var provider = new LanAddressProvider(() => new[]
        {
            Nic("down", OperationalStatus.Down, NetworkInterfaceType.Ethernet, "192.168.5.5"),
            Nic("lo", OperationalStatus.Up, NetworkInterfaceType.Loopback, "127.0.0.1"),
            Nic("vpn", OperationalStatus.Up, NetworkInterfaceType.Tunnel, "10.8.0.2"),
            Nic("eth", OperationalStatus.Up, NetworkInterfaceType.Ethernet, "127.0.0.2", "192.168.9.9"),
        });
        Assert.Equal(new[] { "192.168.9.9" }, provider.GetPrivateIPv4Addresses().Select(a => a.ToString()));
    }

    [Theory]
    [InlineData("172.15.0.1")]
    [InlineData("172.32.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("100.64.0.1")]
    public void NonPrivateRanges_Excluded(string address)
    {
        var provider = new LanAddressProvider(() => new[] { Nic("eth", OperationalStatus.Up, NetworkInterfaceType.Ethernet, address) });
        Assert.Empty(provider.GetPrivateIPv4Addresses());
    }

    [Fact]
    public void MappedIPv6_IsUnwrapped()
    {
        var provider = new LanAddressProvider(() => new[] { Nic("eth", OperationalStatus.Up, NetworkInterfaceType.Ethernet, "::ffff:192.168.3.4") });
        Assert.Equal("192.168.3.4", Assert.Single(provider.GetPrivateIPv4Addresses()).ToString());
    }

    [Fact]
    public void ThrowingSource_ReturnsEmpty()
    {
        var provider = new LanAddressProvider(() => throw new NetworkInformationException());
        Assert.Empty(provider.GetPrivateIPv4Addresses());
    }

    [Fact]
    public void RealSystem_DoesNotThrow_AndReturnsOnlyPrivate()
    {
        var addresses = new LanAddressProvider().GetPrivateIPv4Addresses();
        Assert.All(addresses, a => Assert.True(AiEndpointValidator.IsPrivateLanHost(a.ToString())));
    }
}

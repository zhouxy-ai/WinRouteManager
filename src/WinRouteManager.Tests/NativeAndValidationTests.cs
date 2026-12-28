using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using WinRouteManager.Core.Helpers;
using WinRouteManager.Core.Models;
using WinRouteManager.Core.Native;
using WinRouteManager.Core.Services;
using Xunit;

namespace WinRouteManager.Tests;

public sealed class NativeAndValidationTests
{
    [Fact]
    public void NativeStructs_ShouldMatchWindowsNetioapiExactByteSizes()
    {
        Assert.Equal(28, Marshal.SizeOf<SOCKADDR_INET>());
        Assert.Equal(32, Marshal.SizeOf<IP_ADDRESS_PREFIX>());
        Assert.Equal(104, Marshal.SizeOf<MIB_IPFORWARD_ROW2>());
        Assert.Equal(176, Marshal.SizeOf<MIB_IPINTERFACE_ROW>());
    }

    [Fact]
    public void SockAddrInet_ShouldRoundTripIpv4BytesCorrectly()
    {
        var ip = IPAddress.Parse("192.168.10.254");
        var sock = SOCKADDR_INET.FromIpv4(ip);

        Assert.Equal(NativeConstants.AF_INET, sock.Family);
        Assert.Equal(ip, sock.ToIpv4Address());
    }

    [Fact]
    public void IpValidationHelper_ShouldParseIpv4AndMaskCidrHostBits()
    {
        Assert.True(IpValidationHelper.TryParseIpv4Target("10.20.30.45/24", out var parsed, out _));
        Assert.NotNull(parsed);
        Assert.Equal("10.20.30.45", parsed!.QueryIp.ToString());
        Assert.Equal("10.20.30.0", parsed.NetworkAddress.ToString());
        Assert.Equal((byte)24, parsed.PrefixLength);
        Assert.Equal("255.255.255.0", IpValidationHelper.PrefixLengthToSubnetMask(24));
    }

    [Theory]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("999.1.1.1")]
    [InlineData("10.0.0.1/33")]
    [InlineData("")]
    public void IpValidationHelper_ShouldRejectInvalidOrIpv6Input(string input)
    {
        Assert.False(IpValidationHelper.TryParseIpv4Target(input, out _, out var err));
        Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("127.0.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("0.0.0.0")]
    public void IpValidationHelper_ShouldBlockDangerousTargets(string input)
    {
        Assert.True(IpValidationHelper.TryParseIpv4Target(input, out var parsed, out _));
        Assert.False(IpValidationHelper.ValidateModifiableTarget(parsed!, out _));
    }

    [Fact]
    public void AdapterClassifier_ShouldClassifyPhysicalAndVpnAdaptersAndResolveNextHops()
    {
        Assert.Equal(
            EgressAdapterKind.Physical,
            AdapterClassifier.Classify("以太网", "Intel(R) Ethernet Controller I225-V", NetworkInterfaceType.Ethernet));

        Assert.Equal(
            EgressAdapterKind.VpnOrTunnel,
            AdapterClassifier.Classify("Clash", "Wintun Userspace Tunnel", (NetworkInterfaceType)53));

        Assert.Equal(
            EgressAdapterKind.VpnOrTunnel,
            AdapterClassifier.Classify("wg0", "WireGuard Tunnel", NetworkInterfaceType.Tunnel));

        Assert.Equal(
            EgressAdapterKind.VirtualBridge,
            AdapterClassifier.Classify("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", NetworkInterfaceType.Ethernet));

        // 物理网卡优先取配置网关
        Assert.Equal(
            "192.168.1.1",
            AdapterClassifier.ResolveRecommendedNextHop(
                EgressAdapterKind.Physical,
                new[] { "192.168.1.1" },
                Array.Empty<RouteEntry>()));

        // TUN 网卡无网关时回退为 0.0.0.0 (On-Link)
        Assert.Equal(
            "0.0.0.0",
            AdapterClassifier.ResolveRecommendedNextHop(
                EgressAdapterKind.VpnOrTunnel,
                Array.Empty<string>(),
                Array.Empty<RouteEntry>()));
    }
}

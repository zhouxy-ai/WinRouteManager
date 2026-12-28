using System.Net.NetworkInformation;
using WinRouteManager.Core.Models;

namespace WinRouteManager.Core.Services;

/// <summary>
/// 识别本地物理网卡、VPN/代理 TUN 虚拟网卡、二层虚拟桥接网卡，并智能推导路由写入时的默认下一跳网关。
/// </summary>
public static class AdapterClassifier
{
    private static readonly string[] VpnTunnelKeywords =
    {
        "wintun", "wireguard", "tailscale", "clash", "mihomo", "sing-box", "singbox",
        "tun", "vpn", "openvpn", "zerotier", "nekoray", "v2ray", "xray", "shadowsocks",
        "warp", "cloudflare", "fortinet", "anyconnect", "globalprotect", "pulse",
        "nordlynx", "mullvad", "astrill", "flclash", "verge", "meta", "hiddify",
        "utun", "pppoe", "ras ", "wan miniport", "l2tp", "sstp", "ikev2", "pptp"
    };

    private static readonly string[] VirtualBridgeKeywords =
    {
        "hyper-v", "vethernet", "vmware", "virtualbox", "wsl", "docker", "loopback", "tap-windows", "softether"
    };

    /// <summary>
    /// Windows IF_TYPE_PROP_VIRTUAL (53)：Wintun / WireGuard / Clash TUN 等三层虚拟网卡常上报此类型。
    /// </summary>
    private const int IfTypePropVirtual = 53;

    public static EgressAdapterKind Classify(string name, string description, NetworkInterfaceType interfaceType)
    {
        var combined = $"{name} {description}".ToLowerInvariant();

        // 优先识别明确的三层 VPN / 代理 TUN 特征
        if (interfaceType == NetworkInterfaceType.Tunnel ||
            interfaceType == NetworkInterfaceType.Ppp ||
            (int)interfaceType == IfTypePropVirtual)
        {
            // 排除纯虚拟桥接（如部分虚拟交换机）
            if (VirtualBridgeKeywords.Any(k => combined.Contains(k)) &&
                !VpnTunnelKeywords.Any(k => combined.Contains(k)))
            {
                return EgressAdapterKind.VirtualBridge;
            }

            return EgressAdapterKind.VpnOrTunnel;
        }

        if (VpnTunnelKeywords.Any(k => combined.Contains(k)))
        {
            // OpenVPN TAP / SoftEther 属于 L2 TAP，仍视为 VPN 出口（但网关推导会自动取其真实网关）
            return EgressAdapterKind.VpnOrTunnel;
        }

        if (VirtualBridgeKeywords.Any(k => combined.Contains(k)))
        {
            return EgressAdapterKind.VirtualBridge;
        }

        if (interfaceType == NetworkInterfaceType.Ethernet ||
            interfaceType == NetworkInterfaceType.GigabitEthernet ||
            interfaceType == NetworkInterfaceType.FastEthernetT ||
            interfaceType == NetworkInterfaceType.FastEthernetFx ||
            interfaceType == NetworkInterfaceType.Wireless80211)
        {
            return EgressAdapterKind.Physical;
        }

        return EgressAdapterKind.VirtualBridge;
    }

    /// <summary>
    /// 自动推导该出口在写入静态 IPv4 路由时应使用的下一跳（NextHop）：
    /// 1. 优先取网卡自身配置的非 0.0.0.0 IPv4 网关；
    /// 2. 其次检查系统路由表中该网卡的默认路由（0.0.0.0/0 或 /1）所使用的非 0.0.0.0 网关；
    /// 3. 对 VPN/TUN 点对点网卡回退为 0.0.0.0（On-Link）。
    /// </summary>
    public static string ResolveRecommendedNextHop(
        EgressAdapterKind kind,
        IReadOnlyList<string> configuredGateways,
        IReadOnlyList<RouteEntry> adapterRoutes)
    {
        var firstRealGateway = configuredGateways
            .FirstOrDefault(g => !string.IsNullOrWhiteSpace(g) && g != "0.0.0.0");

        if (!string.IsNullOrEmpty(firstRealGateway))
        {
            return firstRealGateway;
        }

        var defaultRouteGateway = adapterRoutes
            .Where(r => (r.PrefixLength == 0 && r.DestinationPrefix == "0.0.0.0") ||
                        (r.PrefixLength == 1 && (r.DestinationPrefix == "0.0.0.0" || r.DestinationPrefix == "128.0.0.0")))
            .Select(r => r.NextHop)
            .FirstOrDefault(g => !string.IsNullOrWhiteSpace(g) && g != "0.0.0.0");

        if (!string.IsNullOrEmpty(defaultRouteGateway))
        {
            return defaultRouteGateway;
        }

        // VPN / TUN / PPP 点对点接口直接使用 On-Link (0.0.0.0)
        return "0.0.0.0";
    }
}

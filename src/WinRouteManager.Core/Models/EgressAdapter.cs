namespace WinRouteManager.Core.Models;

/// <summary>
/// 本地网络出口分类。
/// </summary>
public enum EgressAdapterKind
{
    /// <summary>物理有线 / 无线网卡（Ethernet / Wi-Fi）</summary>
    Physical,

    /// <summary>三层 VPN 或代理 TUN 虚拟网卡（WireGuard / Tailscale / Clash / Sing-box / OpenVPN TUN / PPP）</summary>
    VpnOrTunnel,

    /// <summary>其他虚拟网卡（如 Hyper-V / VMware / OpenVPN TAP 等二层虚拟桥接网卡）</summary>
    VirtualBridge
}

/// <summary>
/// 本地 IPv4 网络出口信息。
/// </summary>
public sealed class EgressAdapter
{
    public ulong InterfaceLuid { get; set; }
    public uint InterfaceIndex { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public EgressAdapterKind Kind { get; set; }
    public bool IsUp { get; set; }
    public string Ipv4Address { get; set; } = string.Empty;
    public int PrefixLength { get; set; }

    /// <summary>
    /// 推荐写入静态路由时使用的下一跳 IPv4 地址。
    /// 物理网卡通常为默认网关（如 192.168.1.1）；TUN/点对点 VPN 网卡通常为 0.0.0.0（On-Link）。
    /// </summary>
    public string RecommendedNextHop { get; set; } = "0.0.0.0";

    /// <summary>网卡配置中读取到的所有 IPv4 网关列表。</summary>
    public List<string> Gateways { get; set; } = new();

    /// <summary>Windows IPv4 接口跃点数（Interface Metric）。</summary>
    public uint InterfaceMetric { get; set; }

    /// <summary>是否自动计算接口跃点。</summary>
    public bool UseAutomaticMetric { get; set; }

    /// <summary>MTU 大小。</summary>
    public uint Mtu { get; set; }

    /// <summary>当前是否承担系统默认公网出口（命中 0.0.0.0/0 或 0.0.0.0/1 最佳路由）。</summary>
    public bool IsCurrentDefaultEgress { get; set; }

    /// <summary>如果该出口通过 0.0.0.0/1 + 128.0.0.0/1 接管流量，记录命中的默认前缀提示。</summary>
    public string DefaultRouteHint { get; set; } = string.Empty;

    public string KindDisplay => Kind switch
    {
        EgressAdapterKind.Physical => "物理网卡",
        EgressAdapterKind.VpnOrTunnel => "VPN / TUN",
        EgressAdapterKind.VirtualBridge => "虚拟桥接",
        _ => "其他"
    };

    public string NextHopDisplay =>
        string.IsNullOrWhiteSpace(RecommendedNextHop) || RecommendedNextHop == "0.0.0.0"
            ? "0.0.0.0 (直连/On-Link)"
            : RecommendedNextHop;

    public string StatusDisplay => IsUp ? "在线" : "离线";

    public string DropdownLabel =>
        $"{Name} [{KindDisplay}] — IP: {(string.IsNullOrEmpty(Ipv4Address) ? "无" : Ipv4Address)} | 网关: {NextHopDisplay} (IF #{InterfaceIndex})";
}

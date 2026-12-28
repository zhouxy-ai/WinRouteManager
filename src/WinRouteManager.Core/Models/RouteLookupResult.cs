namespace WinRouteManager.Core.Models;

/// <summary>
/// 对单个 IPv4 地址执行 GetBestRoute2 出口查询的结果。
/// </summary>
public sealed class RouteLookupResult
{
    public bool Success { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;

    /// <summary>用户输入的目标 IPv4 地址（或网段起始地址）。</summary>
    public string TargetIp { get; set; } = string.Empty;

    /// <summary>查询出的实际出口网卡。</summary>
    public EgressAdapter? Adapter { get; set; }

    public ulong InterfaceLuid { get; set; }
    public uint InterfaceIndex { get; set; }

    /// <summary>Windows 选用的本机源 IPv4 地址。</summary>
    public string BestSourceIp { get; set; } = string.Empty;

    /// <summary>下一跳网关（点对点/TUN 直连为 0.0.0.0）。</summary>
    public string NextHop { get; set; } = "0.0.0.0";

    /// <summary>命中的路由前缀（如 0.0.0.0/1、192.168.1.0/24、8.8.8.8/32）。</summary>
    public string MatchedPrefix { get; set; } = string.Empty;
    public byte MatchedPrefixLength { get; set; }

    public uint RouteMetric { get; set; }
    public uint InterfaceMetric { get; set; }
    public uint EffectiveMetric => RouteMetric + InterfaceMetric;

    /// <summary>是否命中了本工具保存的受管规则。</summary>
    public ManagedRule? MatchedManagedRule { get; set; }

    /// <summary>是否存在指向该目标的 /32 主机路由（可能由本工具或外部 VPN 添加）。</summary>
    public bool HasExactHostRoute => MatchedPrefixLength == 32;

    public string MatchedCidr => $"{MatchedPrefix}/{MatchedPrefixLength}";

    public string NextHopDisplay =>
        string.IsNullOrWhiteSpace(NextHop) || NextHop == "0.0.0.0"
            ? "0.0.0.0 (直连/On-Link)"
            : NextHop;
}

namespace WinRouteManager.Core.Models;

/// <summary>
/// Windows IPv4 活动路由表条目。
/// </summary>
public sealed class RouteEntry
{
    public string DestinationPrefix { get; set; } = string.Empty;
    public byte PrefixLength { get; set; }
    public string NextHop { get; set; } = "0.0.0.0";
    public ulong InterfaceLuid { get; set; }
    public uint InterfaceIndex { get; set; }
    public string AdapterName { get; set; } = string.Empty;
    public EgressAdapterKind? AdapterKind { get; set; }
    public uint RouteMetric { get; set; }
    public uint InterfaceMetric { get; set; }
    public uint EffectiveMetric => RouteMetric + InterfaceMetric;
    public uint Protocol { get; set; }
    public uint Origin { get; set; }
    public bool IsManagedByApp { get; set; }

    public string DestinationCidr => $"{DestinationPrefix}/{PrefixLength}";

    public string NextHopDisplay => NextHop == "0.0.0.0" ? "On-Link (0.0.0.0)" : NextHop;

    public string SourceTag
    {
        get
        {
            if (IsManagedByApp) return "本工具受管";
            if (PrefixLength == 1 && (DestinationPrefix == "0.0.0.0" || DestinationPrefix == "128.0.0.0"))
                return "VPN 接管";
            if (PrefixLength == 0 && DestinationPrefix == "0.0.0.0")
                return "默认路由";
            return Origin switch
            {
                0 => "手动/静态",
                1 => "系统内置",
                2 => "DHCP",
                3 => "路由通告",
                _ => "系统路由"
            };
        }
    }
}

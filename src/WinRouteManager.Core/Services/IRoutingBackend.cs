using System.Net;
using WinRouteManager.Core.Models;

namespace WinRouteManager.Core.Services;

public sealed class BestRouteQueryOutput
{
    public bool Success { get; set; }
    public uint ErrorCode { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
    public ulong InterfaceLuid { get; set; }
    public uint InterfaceIndex { get; set; }
    public string DestinationPrefix { get; set; } = string.Empty;
    public byte PrefixLength { get; set; }
    public string NextHop { get; set; } = "0.0.0.0";
    public string BestSourceIp { get; set; } = string.Empty;
    public uint RouteMetric { get; set; }
}

/// <summary>
/// 底层操作系统路由后端抽象（生产环境使用 Windows iphlpapi.dll，单元测试可注入内存模拟实现）。
/// </summary>
public interface IRoutingBackend
{
    bool IsCurrentProcessAdministrator();
    IReadOnlyList<RouteEntry> GetIpv4Routes();
    IReadOnlyList<EgressAdapter> GetAdapters(IReadOnlyList<RouteEntry>? preloadedRoutes = null);
    BestRouteQueryOutput QueryBestIpv4Route(IPAddress destination);

    uint CreateOrUpdateIpv4Route(
        ulong interfaceLuid,
        uint interfaceIndex,
        IPAddress destinationNetwork,
        byte prefixLength,
        IPAddress nextHop,
        uint routeMetric);

    uint DeleteIpv4Route(
        ulong interfaceLuid,
        uint interfaceIndex,
        IPAddress destinationNetwork,
        byte prefixLength,
        IPAddress nextHop);

    bool TryAddWindowsPersistentRoute(
        IPAddress destinationNetwork,
        byte prefixLength,
        IPAddress nextHop,
        uint metric,
        uint interfaceIndex,
        out string error);

    void TryDeleteWindowsPersistentRoute(
        IPAddress destinationNetwork,
        byte prefixLength,
        IPAddress nextHop);
}

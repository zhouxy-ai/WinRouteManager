using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Principal;
using WinRouteManager.Core.Helpers;
using WinRouteManager.Core.Models;
using WinRouteManager.Core.Native;

namespace WinRouteManager.Core.Services;

/// <summary>
/// 基于 Windows IP Helper API (iphlpapi.dll) 的真实 IPv4 路由后端实现。
/// </summary>
public sealed class WindowsRoutingBackend : IRoutingBackend
{
    private static readonly IPAddress PublicProbeIp = IPAddress.Parse("1.1.1.1");

    public bool IsCurrentProcessAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return CheckWindowsAdmin();
    }

    [SupportedOSPlatform("windows")]
    private static bool CheckWindowsAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public IReadOnlyList<RouteEntry> GetIpv4Routes()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Array.Empty<RouteEntry>();
        }

        uint status = IpHlpApiNative.GetIpForwardTable2(NativeConstants.AF_INET, out IntPtr tablePtr);
        if (status != NativeConstants.NO_ERROR || tablePtr == IntPtr.Zero)
        {
            return Array.Empty<RouteEntry>();
        }

        try
        {
            var rows = IpHlpApiNative.ReadForwardTable(tablePtr);
            var metricCache = new Dictionary<ulong, uint>();
            var routes = new List<RouteEntry>(rows.Count);

            foreach (var row in rows)
            {
                if (row.DestinationPrefix.Prefix.Family != NativeConstants.AF_INET)
                {
                    continue;
                }

                if (!metricCache.TryGetValue(row.InterfaceLuid, out uint ifMetric))
                {
                    ifMetric = QueryInterfaceMetric(row.InterfaceLuid, row.InterfaceIndex).Metric;
                    metricCache[row.InterfaceLuid] = ifMetric;
                }

                routes.Add(new RouteEntry
                {
                    DestinationPrefix = row.DestinationPrefix.Prefix.ToIpv4Address().ToString(),
                    PrefixLength = row.DestinationPrefix.PrefixLength,
                    NextHop = row.NextHop.Family == NativeConstants.AF_INET
                        ? row.NextHop.ToIpv4Address().ToString()
                        : "0.0.0.0",
                    InterfaceLuid = row.InterfaceLuid,
                    InterfaceIndex = row.InterfaceIndex,
                    RouteMetric = row.Metric,
                    InterfaceMetric = ifMetric,
                    Protocol = row.Protocol,
                    Origin = row.Origin
                });
            }

            return routes;
        }
        finally
        {
            IpHlpApiNative.FreeMibTable(tablePtr);
        }
    }

    public IReadOnlyList<EgressAdapter> GetAdapters(IReadOnlyList<RouteEntry>? preloadedRoutes = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Array.Empty<EgressAdapter>();
        }

        var routes = preloadedRoutes ?? GetIpv4Routes();
        var routesByLuid = routes.GroupBy(r => r.InterfaceLuid)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<RouteEntry>)g.ToList());

        var defaultProbe = QueryBestIpv4Route(PublicProbeIp);
        var adapters = new List<EgressAdapter>();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            IPInterfaceProperties ipProps;
            IPv4InterfaceProperties? ipv4Props;
            try
            {
                ipProps = ni.GetIPProperties();
                ipv4Props = ipProps.GetIPv4Properties();
            }
            catch
            {
                continue;
            }

            if (ipv4Props == null)
            {
                continue;
            }

            uint ifIndex = (uint)ipv4Props.Index;
            if (IpHlpApiNative.ConvertInterfaceIndexToLuid(ifIndex, out ulong luid) != NativeConstants.NO_ERROR)
            {
                continue;
            }

            var ipv4Unicast = ipProps.UnicastAddresses
                .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);

            var gateways = ipProps.GatewayAddresses
                .Where(g => g.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(g => g.Address.ToString())
                .Distinct()
                .ToList();

            var ifInfo = QueryInterfaceMetric(luid, ifIndex);
            var kind = AdapterClassifier.Classify(ni.Name, ni.Description, ni.NetworkInterfaceType);

            routesByLuid.TryGetValue(luid, out var adapterRoutes);
            adapterRoutes ??= Array.Empty<RouteEntry>();

            // 过滤掉既不在线、又无 IPv4 地址且无任何路由的幽灵虚拟设备
            bool isUp = ni.OperationalStatus == OperationalStatus.Up;
            if (!isUp && ipv4Unicast == null && gateways.Count == 0 && adapterRoutes.Count == 0)
            {
                continue;
            }

            string recommendedNextHop = AdapterClassifier.ResolveRecommendedNextHop(kind, gateways, adapterRoutes);
            bool isDefault = defaultProbe.Success && defaultProbe.InterfaceLuid == luid;
            string defaultHint = string.Empty;
            if (isDefault)
            {
                defaultHint = defaultProbe.PrefixLength == 1
                    ? $"通过 {defaultProbe.DestinationPrefix}/1 接管全局"
                    : $"命中 {defaultProbe.DestinationPrefix}/{defaultProbe.PrefixLength}";
            }

            adapters.Add(new EgressAdapter
            {
                InterfaceLuid = luid,
                InterfaceIndex = ifIndex,
                Name = ni.Name,
                Description = ni.Description,
                Kind = kind,
                IsUp = isUp,
                Ipv4Address = ipv4Unicast?.Address.ToString() ?? string.Empty,
                PrefixLength = ipv4Unicast?.PrefixLength ?? 0,
                Gateways = gateways,
                RecommendedNextHop = recommendedNextHop,
                InterfaceMetric = ifInfo.Metric,
                UseAutomaticMetric = ifInfo.UseAutomaticMetric,
                Mtu = ifInfo.Mtu,
                IsCurrentDefaultEgress = isDefault,
                DefaultRouteHint = defaultHint
            });
        }

        // 排序：默认出口优先 -> 在线优先 -> 跃点数低的优先 -> 名称
        return adapters
            .OrderByDescending(a => a.IsCurrentDefaultEgress)
            .ThenByDescending(a => a.IsUp)
            .ThenBy(a => a.InterfaceMetric)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public BestRouteQueryOutput QueryBestIpv4Route(IPAddress destination)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new BestRouteQueryOutput
            {
                Success = false,
                ErrorMessage = "当前运行环境不是 Windows，无法调用 GetBestRoute2。"
            };
        }

        var destSock = SOCKADDR_INET.FromIpv4(destination);
        uint status = IpHlpApiNative.GetBestRoute2(
            IntPtr.Zero,
            0,
            IntPtr.Zero,
            ref destSock,
            0,
            out MIB_IPFORWARD_ROW2 bestRoute,
            out SOCKADDR_INET bestSource);

        if (status != NativeConstants.NO_ERROR)
        {
            return new BestRouteQueryOutput
            {
                Success = false,
                ErrorCode = status,
                ErrorMessage = IpHlpApiNative.FormatWin32Error(status)
            };
        }

        return new BestRouteQueryOutput
        {
            Success = true,
            ErrorCode = NativeConstants.NO_ERROR,
            InterfaceLuid = bestRoute.InterfaceLuid,
            InterfaceIndex = bestRoute.InterfaceIndex,
            DestinationPrefix = bestRoute.DestinationPrefix.Prefix.ToIpv4Address().ToString(),
            PrefixLength = bestRoute.DestinationPrefix.PrefixLength,
            NextHop = bestRoute.NextHop.Family == NativeConstants.AF_INET
                ? bestRoute.NextHop.ToIpv4Address().ToString()
                : "0.0.0.0",
            BestSourceIp = bestSource.Family == NativeConstants.AF_INET
                ? bestSource.ToIpv4Address().ToString()
                : string.Empty,
            RouteMetric = bestRoute.Metric
        };
    }

    public uint CreateOrUpdateIpv4Route(
        ulong interfaceLuid,
        uint interfaceIndex,
        IPAddress destinationNetwork,
        byte prefixLength,
        IPAddress nextHop,
        uint routeMetric)
    {
        if (!OperatingSystem.IsWindows())
        {
            return NativeConstants.ERROR_NOT_FOUND;
        }

        IpHlpApiNative.InitializeIpForwardEntry(out MIB_IPFORWARD_ROW2 row);
        row.InterfaceLuid = interfaceLuid;
        row.InterfaceIndex = interfaceIndex;
        row.DestinationPrefix = new IP_ADDRESS_PREFIX
        {
            Prefix = SOCKADDR_INET.FromIpv4(destinationNetwork),
            PrefixLength = prefixLength
        };
        row.NextHop = SOCKADDR_INET.FromIpv4(nextHop);
        row.SitePrefixLength = 0;
        row.ValidLifetime = NativeConstants.INFINITE_LIFETIME;
        row.PreferredLifetime = NativeConstants.INFINITE_LIFETIME;
        row.Metric = routeMetric;
        row.Protocol = NativeConstants.MIB_IPPROTO_NETMGMT;
        row.Origin = NativeConstants.NL_ROUTE_ORIGIN_MANUAL;
        row.Loopback = 0;
        row.AutoconfigureAddress = 0;
        row.Publish = 0;
        row.Immortal = 0;

        uint status = IpHlpApiNative.CreateIpForwardEntry2(ref row);
        if (status == NativeConstants.ERROR_OBJECT_ALREADY_EXISTS)
        {
            status = IpHlpApiNative.SetIpForwardEntry2(ref row);
        }

        return status;
    }

    public uint DeleteIpv4Route(
        ulong interfaceLuid,
        uint interfaceIndex,
        IPAddress destinationNetwork,
        byte prefixLength,
        IPAddress nextHop)
    {
        if (!OperatingSystem.IsWindows())
        {
            return NativeConstants.ERROR_NOT_FOUND;
        }

        IpHlpApiNative.InitializeIpForwardEntry(out MIB_IPFORWARD_ROW2 row);
        row.InterfaceLuid = interfaceLuid;
        row.InterfaceIndex = interfaceIndex;
        row.DestinationPrefix = new IP_ADDRESS_PREFIX
        {
            Prefix = SOCKADDR_INET.FromIpv4(destinationNetwork),
            PrefixLength = prefixLength
        };
        row.NextHop = SOCKADDR_INET.FromIpv4(nextHop);

        return IpHlpApiNative.DeleteIpForwardEntry2(ref row);
    }

    public bool TryAddWindowsPersistentRoute(
        IPAddress destinationNetwork,
        byte prefixLength,
        IPAddress nextHop,
        uint metric,
        uint interfaceIndex,
        out string error)
    {
        error = string.Empty;
        if (!OperatingSystem.IsWindows())
        {
            error = "仅支持 Windows 系统。";
            return false;
        }

        // Windows route.exe -p 仅对带真实网关的常规路由表现可靠；metric 最小为 1
        uint safeMetric = metric == 0 ? 1 : metric;
        string mask = IpValidationHelper.PrefixLengthToSubnetMask(prefixLength);
        string args = $"-p add {destinationNetwork} mask {mask} {nextHop} metric {safeMetric} if {interfaceIndex}";
        return RunRouteExe(args, out error);
    }

    public void TryDeleteWindowsPersistentRoute(
        IPAddress destinationNetwork,
        byte prefixLength,
        IPAddress nextHop)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string mask = IpValidationHelper.PrefixLengthToSubnetMask(prefixLength);
        RunRouteExe($"delete {destinationNetwork} mask {mask} {nextHop}", out _);
    }

    private static bool RunRouteExe(string arguments, out string error)
    {
        error = string.Empty;
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "route.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            proc.Start();
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(4000);

            if (proc.ExitCode == 0)
            {
                return true;
            }

            error = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static (uint Metric, bool UseAutomaticMetric, uint Mtu) QueryInterfaceMetric(ulong luid, uint ifIndex)
    {
        IpHlpApiNative.InitializeIpInterfaceEntry(out MIB_IPINTERFACE_ROW row);
        row.Family = NativeConstants.AF_INET;
        row.InterfaceLuid = luid;
        row.InterfaceIndex = ifIndex;

        uint status = IpHlpApiNative.GetIpInterfaceEntry(ref row);
        if (status == NativeConstants.NO_ERROR)
        {
            return (row.Metric, row.UseAutomaticMetric != 0, row.NlMtu);
        }

        return (0, true, 1500);
    }
}

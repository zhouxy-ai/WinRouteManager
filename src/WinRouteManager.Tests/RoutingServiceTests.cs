using System.Net;
using WinRouteManager.Core.Helpers;
using WinRouteManager.Core.Models;
using WinRouteManager.Core.Native;
using WinRouteManager.Core.Services;
using Xunit;

namespace WinRouteManager.Tests;

/// <summary>
/// 模拟 Windows IPv4 路由表（实现标准最长前缀匹配 LPM + 有效跃点选路）。
/// </summary>
internal sealed class FakeRoutingBackend : IRoutingBackend
{
    public List<EgressAdapter> Adapters { get; } = new();
    public List<RouteEntry> Routes { get; } = new();
    public bool IsAdmin { get; set; } = true;

    public bool IsCurrentProcessAdministrator() => IsAdmin;

    public IReadOnlyList<RouteEntry> GetIpv4Routes() =>
        Routes.Select(r => new RouteEntry
        {
            DestinationPrefix = r.DestinationPrefix,
            PrefixLength = r.PrefixLength,
            NextHop = r.NextHop,
            InterfaceLuid = r.InterfaceLuid,
            InterfaceIndex = r.InterfaceIndex,
            RouteMetric = r.RouteMetric,
            InterfaceMetric = Adapters.FirstOrDefault(a => a.InterfaceLuid == r.InterfaceLuid)?.InterfaceMetric ?? r.InterfaceMetric,
            Protocol = r.Protocol,
            Origin = r.Origin
        }).ToList();

    public IReadOnlyList<EgressAdapter> GetAdapters(IReadOnlyList<RouteEntry>? preloadedRoutes = null)
    {
        var probe = QueryBestIpv4Route(IPAddress.Parse("1.1.1.1"));
        foreach (var ad in Adapters)
        {
            ad.IsCurrentDefaultEgress = probe.Success && probe.InterfaceLuid == ad.InterfaceLuid;
        }
        return Adapters.ToList();
    }

    public BestRouteQueryOutput QueryBestIpv4Route(IPAddress destination)
    {
        uint targetVal = IpValidationHelper.Ipv4ToUInt32BigEndian(destination);
        var activeAdapters = Adapters.Where(a => a.IsUp).ToDictionary(a => a.InterfaceLuid);

        var candidates = new List<(RouteEntry Route, EgressAdapter Adapter, uint EffectiveMetric)>();
        foreach (var r in Routes)
        {
            if (!activeAdapters.TryGetValue(r.InterfaceLuid, out var adapter))
            {
                continue;
            }

            uint netVal = IpValidationHelper.Ipv4ToUInt32BigEndian(IPAddress.Parse(r.DestinationPrefix));
            uint mask = r.PrefixLength == 0 ? 0u : uint.MaxValue << (32 - r.PrefixLength);
            if ((targetVal & mask) == (netVal & mask))
            {
                candidates.Add((r, adapter, r.RouteMetric + adapter.InterfaceMetric));
            }
        }

        if (candidates.Count == 0)
        {
            return new BestRouteQueryOutput
            {
                Success = false,
                ErrorCode = NativeConstants.ERROR_NETWORK_UNREACHABLE,
                ErrorMessage = "网络不可达"
            };
        }

        var winner = candidates
            .OrderByDescending(c => c.Route.PrefixLength)
            .ThenBy(c => c.EffectiveMetric)
            .First();

        return new BestRouteQueryOutput
        {
            Success = true,
            InterfaceLuid = winner.Route.InterfaceLuid,
            InterfaceIndex = winner.Route.InterfaceIndex,
            DestinationPrefix = winner.Route.DestinationPrefix,
            PrefixLength = winner.Route.PrefixLength,
            NextHop = winner.Route.NextHop,
            BestSourceIp = winner.Adapter.Ipv4Address,
            RouteMetric = winner.Route.RouteMetric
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
        var existing = Routes.FirstOrDefault(r =>
            r.InterfaceLuid == interfaceLuid &&
            r.DestinationPrefix == destinationNetwork.ToString() &&
            r.PrefixLength == prefixLength &&
            r.NextHop == nextHop.ToString());

        if (existing != null)
        {
            existing.RouteMetric = routeMetric;
            return NativeConstants.NO_ERROR;
        }

        Routes.Add(new RouteEntry
        {
            DestinationPrefix = destinationNetwork.ToString(),
            PrefixLength = prefixLength,
            NextHop = nextHop.ToString(),
            InterfaceLuid = interfaceLuid,
            InterfaceIndex = interfaceIndex,
            RouteMetric = routeMetric,
            Protocol = NativeConstants.MIB_IPPROTO_NETMGMT,
            Origin = NativeConstants.NL_ROUTE_ORIGIN_MANUAL
        });

        return NativeConstants.NO_ERROR;
    }

    public uint DeleteIpv4Route(
        ulong interfaceLuid,
        uint interfaceIndex,
        IPAddress destinationNetwork,
        byte prefixLength,
        IPAddress nextHop)
    {
        int removed = Routes.RemoveAll(r =>
            r.InterfaceLuid == interfaceLuid &&
            r.DestinationPrefix == destinationNetwork.ToString() &&
            r.PrefixLength == prefixLength &&
            r.NextHop == nextHop.ToString());

        return removed > 0 ? NativeConstants.NO_ERROR : NativeConstants.ERROR_NOT_FOUND;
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
        return true;
    }

    public void TryDeleteWindowsPersistentRoute(IPAddress destinationNetwork, byte prefixLength, IPAddress nextHop) { }
}

public sealed class RoutingServiceTests : IDisposable
{
    private readonly string _tempStoreFile;

    public RoutingServiceTests()
    {
        _tempStoreFile = Path.Combine(Path.GetTempPath(), $"winroute-test-{Guid.NewGuid():N}.json");
    }

    public void Dispose()
    {
        if (File.Exists(_tempStoreFile))
        {
            File.Delete(_tempStoreFile);
        }
    }

    private static (FakeRoutingBackend Backend, EgressAdapter Eth, EgressAdapter ClashTun) CreateDualExitBackend()
    {
        var backend = new FakeRoutingBackend();
        var eth = new EgressAdapter
        {
            InterfaceLuid = 1001,
            InterfaceIndex = 12,
            Name = "以太网",
            Description = "Intel I225-V",
            Kind = EgressAdapterKind.Physical,
            IsUp = true,
            Ipv4Address = "192.168.1.100",
            PrefixLength = 24,
            Gateways = new List<string> { "192.168.1.1" },
            RecommendedNextHop = "192.168.1.1",
            InterfaceMetric = 25
        };

        var clash = new EgressAdapter
        {
            InterfaceLuid = 2002,
            InterfaceIndex = 24,
            Name = "Clash Meta TUN",
            Description = "Wintun Userspace Tunnel",
            Kind = EgressAdapterKind.VpnOrTunnel,
            IsUp = true,
            Ipv4Address = "198.18.0.1",
            PrefixLength = 16,
            Gateways = new List<string>(),
            RecommendedNextHop = "0.0.0.0",
            InterfaceMetric = 5
        };

        backend.Adapters.Add(eth);
        backend.Adapters.Add(clash);

        // 模拟 Clash 全局接管（0.0.0.0/1 + 128.0.0.0/1）+ 以太网默认路由（0.0.0.0/0）
        backend.Routes.Add(new RouteEntry { DestinationPrefix = "0.0.0.0", PrefixLength = 1, NextHop = "0.0.0.0", InterfaceLuid = clash.InterfaceLuid, InterfaceIndex = clash.InterfaceIndex, RouteMetric = 0 });
        backend.Routes.Add(new RouteEntry { DestinationPrefix = "128.0.0.0", PrefixLength = 1, NextHop = "0.0.0.0", InterfaceLuid = clash.InterfaceLuid, InterfaceIndex = clash.InterfaceIndex, RouteMetric = 0 });
        backend.Routes.Add(new RouteEntry { DestinationPrefix = "0.0.0.0", PrefixLength = 0, NextHop = "192.168.1.1", InterfaceLuid = eth.InterfaceLuid, InterfaceIndex = eth.InterfaceIndex, RouteMetric = 0 });

        return (backend, eth, clash);
    }

    [Fact]
    public void SwitchFromVpnGlobalToPhysicalEthernet_AndRestoreDefault_ShouldVerifyViaBestRoute()
    {
        var (backend, eth, clash) = CreateDualExitBackend();
        var store = new RuleStoreService(_tempStoreFile);
        var service = new RoutingService(backend, store);

        // 1. 初始查询 8.8.8.8 应走 Clash TUN (命中 0.0.0.0/1)
        var initial = service.LookupIp("8.8.8.8");
        Assert.True(initial.Success);
        Assert.Equal(clash.InterfaceLuid, initial.InterfaceLuid);
        Assert.Equal("0.0.0.0/1", initial.MatchedCidr);

        // 2. 将 8.8.8.8 改走物理以太网
        var switchRes = service.SwitchRoute(new SwitchRouteRequest
        {
            TargetInput = "8.8.8.8",
            TargetAdapter = eth,
            Note = "测试直连",
            SaveToRuleStore = true
        });

        Assert.True(switchRes.Success);
        Assert.True(switchRes.VerifiedEffective);
        Assert.Equal(eth.InterfaceLuid, switchRes.After!.InterfaceLuid);
        Assert.Equal("8.8.8.8/32", switchRes.After.MatchedCidr);
        Assert.Equal("192.168.1.1", switchRes.After.NextHop);

        // 3. 恢复默认出口，应重新回到 Clash TUN
        var restoreRes = service.DeleteRuleAndRestoreDefault("8.8.8.8", 32);
        Assert.True(restoreRes.Success);
        Assert.Equal(clash.InterfaceLuid, restoreRes.After!.InterfaceLuid);
        Assert.Empty(store.GetRules());
    }

    [Fact]
    public void VpnReconnectWithNewLuid_ShouldDetectMissingRuleAndReapplySuccessfully()
    {
        var (backend, eth, clash) = CreateDualExitBackend();
        // 移除全局 /1，让默认走以太网，然后单独把 1.1.1.1 指向 Clash TUN
        backend.Routes.RemoveAll(r => r.PrefixLength == 1);

        var store = new RuleStoreService(_tempStoreFile);
        var service = new RoutingService(backend, store);

        var res = service.SwitchRoute(new SwitchRouteRequest
        {
            TargetInput = "1.1.1.1",
            TargetAdapter = clash,
            Note = "走 TUN 出口",
            SaveToRuleStore = true
        });
        Assert.True(res.Success && res.VerifiedEffective);

        // 模拟 VPN 重启：原 /32 路由丢失，且新生成的 Wintun 网卡换了全新的 LUID 和 InterfaceIndex
        backend.Routes.RemoveAll(r => r.DestinationPrefix == "1.1.1.1");
        clash.InterfaceLuid = 9999;
        clash.InterfaceIndex = 48;

        var snapshotBefore = service.GetSnapshot();
        var savedRule = Assert.Single(snapshotBefore.ManagedRules);
        Assert.Equal(ManagedRuleStatus.MissingInSystem, savedRule.Status);

        // 一键恢复应自动通过 名称+描述 找到新 LUID 的 TUN 网卡并重新生效
        var (restored, failed, _) = service.ReapplyAllInvalidRules();
        Assert.Equal(1, restored);
        Assert.Equal(0, failed);

        var afterLookup = service.LookupIp("1.1.1.1");
        Assert.Equal((ulong)9999, afterLookup.InterfaceLuid);
        Assert.Equal("0.0.0.0", afterLookup.NextHop);
    }

    [Fact]
    public void SwitchRoute_ShouldBlockRoutingGatewayIpToAnotherAdapterAndOfflineAdapter()
    {
        var (backend, eth, clash) = CreateDualExitBackend();
        var store = new RuleStoreService(_tempStoreFile);
        var service = new RoutingService(backend, store);

        // 禁止把以太网网关 192.168.1.1 改指到 Clash TUN
        var gwResult = service.SwitchRoute(new SwitchRouteRequest
        {
            TargetInput = "192.168.1.1",
            TargetAdapter = clash
        });
        Assert.False(gwResult.Success);
        Assert.Contains("安全拦截", gwResult.Message);

        // 禁止切换到离线网卡
        eth.IsUp = false;
        var offlineResult = service.SwitchRoute(new SwitchRouteRequest
        {
            TargetInput = "8.8.8.8",
            TargetAdapter = eth
        });
        Assert.False(offlineResult.Success);
        Assert.Contains("离线", offlineResult.Message);
    }

    [Fact]
    public void RuleStore_ShouldPersistExportAndImportCorrectly()
    {
        var exportFile = Path.Combine(Path.GetTempPath(), $"winroute-export-{Guid.NewGuid():N}.json");
        try
        {
            var store1 = new RuleStoreService(_tempStoreFile);
            store1.UpsertRule(new ManagedRule
            {
                DestinationIp = "10.20.30.0",
                PrefixLength = 24,
                AdapterLuid = 1001,
                AdapterName = "以太网",
                NextHop = "192.168.1.1",
                Note = "公司内网"
            });
            store1.ExportToFile(exportFile);

            var secondStoreFile = Path.Combine(Path.GetTempPath(), $"winroute-test2-{Guid.NewGuid():N}.json");
            try
            {
                var store2 = new RuleStoreService(secondStoreFile);
                int imported = store2.ImportFromFile(exportFile);
                Assert.Equal(1, imported);

                var rule = Assert.Single(store2.GetRules());
                Assert.Equal("10.20.30.0/24", rule.DestinationCidr);
                Assert.Equal("公司内网", rule.Note);
            }
            finally
            {
                if (File.Exists(secondStoreFile)) File.Delete(secondStoreFile);
            }
        }
        finally
        {
            if (File.Exists(exportFile)) File.Delete(exportFile);
        }
    }
}

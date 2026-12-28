using System.Net;
using WinRouteManager.Core.Helpers;
using WinRouteManager.Core.Models;
using WinRouteManager.Core.Native;

namespace WinRouteManager.Core.Services;

public sealed class RoutingSnapshot
{
    public bool IsAdministrator { get; set; }
    public IReadOnlyList<EgressAdapter> Adapters { get; set; } = Array.Empty<EgressAdapter>();
    public IReadOnlyList<RouteEntry> Routes { get; set; } = Array.Empty<RouteEntry>();
    public IReadOnlyList<ManagedRule> ManagedRules { get; set; } = Array.Empty<ManagedRule>();
    public EgressAdapter? DefaultEgress { get; set; }
    public int OnlineAdapterCount => Adapters.Count(a => a.IsUp);
    public int PhysicalOnlineCount => Adapters.Count(a => a.IsUp && a.Kind == EgressAdapterKind.Physical);
    public int VpnOnlineCount => Adapters.Count(a => a.IsUp && a.Kind == EgressAdapterKind.VpnOrTunnel);
    public int ActiveRuleCount => ManagedRules.Count(r => r.Status == ManagedRuleStatus.Active);
    public int InvalidRuleCount => ManagedRules.Count(r => r.Status != ManagedRuleStatus.Active);
}

public sealed class SwitchRouteRequest
{
    public string TargetInput { get; set; } = string.Empty;
    public required EgressAdapter TargetAdapter { get; set; }
    public string? CustomNextHop { get; set; }
    public uint? CustomMetric { get; set; }
    public string Note { get; set; } = string.Empty;
    public bool SaveToRuleStore { get; set; } = true;
    public bool SyncWindowsPersistentStore { get; set; }
    public bool ReplaceCompetingSamePrefixRoutes { get; set; } = true;
}

/// <summary>
/// IPv4 多出口路由核心业务服务：负责出口扫描、最佳出口查询、路由切换、冲突校验、规则恢复与默认还原。
/// </summary>
public sealed class RoutingService
{
    private readonly IRoutingBackend _backend;
    private readonly RuleStoreService _ruleStore;

    public RoutingService(IRoutingBackend backend, RuleStoreService ruleStore)
    {
        _backend = backend;
        _ruleStore = ruleStore;
    }

    public bool IsAdministrator => _backend.IsCurrentProcessAdministrator();

    public IReadOnlyList<string> GetRecentQueries() => _ruleStore.GetRecentQueries();

    public RoutingSnapshot GetSnapshot()
    {
        var routes = _backend.GetIpv4Routes().ToList();
        var adapters = _backend.GetAdapters(routes).ToList();
        var adapterByLuid = adapters.ToDictionary(a => a.InterfaceLuid);
        var rules = _ruleStore.GetRules().ToList();

        // 标注每一条系统路由对应的网卡名称及是否由本工具管理
        foreach (var route in routes)
        {
            if (adapterByLuid.TryGetValue(route.InterfaceLuid, out var ad))
            {
                route.AdapterName = ad.Name;
                route.AdapterKind = ad.Kind;
            }
            else
            {
                route.AdapterName = $"接口 #{route.InterfaceIndex}";
            }

            route.IsManagedByApp = rules.Any(r =>
                string.Equals(r.DestinationIp, route.DestinationPrefix, StringComparison.OrdinalIgnoreCase) &&
                r.PrefixLength == route.PrefixLength &&
                (r.AdapterLuid == route.InterfaceLuid ||
                 (!string.IsNullOrEmpty(r.AdapterName) &&
                  string.Equals(r.AdapterName, route.AdapterName, StringComparison.OrdinalIgnoreCase))));
        }

        // 核对每一条受管规则的当前真实状态
        foreach (var rule in rules)
        {
            EvaluateRuleStatus(rule, adapters, routes);
        }

        return new RoutingSnapshot
        {
            IsAdministrator = _backend.IsCurrentProcessAdministrator(),
            Adapters = adapters,
            Routes = routes,
            ManagedRules = rules,
            DefaultEgress = adapters.FirstOrDefault(a => a.IsCurrentDefaultEgress)
        };
    }

    public RouteLookupResult LookupIp(string targetInput, bool recordHistory = true)
    {
        if (!IpValidationHelper.TryParseIpv4Target(targetInput, out var parsed, out string parseError))
        {
            return new RouteLookupResult
            {
                Success = false,
                TargetIp = targetInput?.Trim() ?? string.Empty,
                ErrorMessage = parseError
            };
        }

        var routes = _backend.GetIpv4Routes();
        var adapters = _backend.GetAdapters(routes);
        var query = _backend.QueryBestIpv4Route(parsed!.QueryIp);

        if (!query.Success)
        {
            return new RouteLookupResult
            {
                Success = false,
                TargetIp = parsed.QueryIp.ToString(),
                ErrorMessage = query.ErrorMessage
            };
        }

        var adapter = adapters.FirstOrDefault(a => a.InterfaceLuid == query.InterfaceLuid)
                      ?? adapters.FirstOrDefault(a => a.InterfaceIndex == query.InterfaceIndex);

        var matchedRule = _ruleStore.FindRuleByDestination(parsed.NetworkAddress.ToString(), parsed.PrefixLength)
                          ?? _ruleStore.FindRuleByDestination(query.DestinationPrefix, query.PrefixLength);

        if (recordHistory)
        {
            _ruleStore.AddRecentQuery(parsed.PrefixLength == 32 ? parsed.QueryIp.ToString() : parsed.Cidr);
        }

        return new RouteLookupResult
        {
            Success = true,
            TargetIp = parsed.QueryIp.ToString(),
            Adapter = adapter,
            InterfaceLuid = query.InterfaceLuid,
            InterfaceIndex = query.InterfaceIndex,
            BestSourceIp = query.BestSourceIp,
            NextHop = query.NextHop,
            MatchedPrefix = query.DestinationPrefix,
            MatchedPrefixLength = query.PrefixLength,
            RouteMetric = query.RouteMetric,
            InterfaceMetric = adapter?.InterfaceMetric ?? 0,
            MatchedManagedRule = matchedRule
        };
    }

    public SwitchRouteResult SwitchRoute(SwitchRouteRequest request)
    {
        if (!IpValidationHelper.TryParseIpv4Target(request.TargetInput, out var parsed, out string parseError))
        {
            return new SwitchRouteResult { Success = false, Message = parseError };
        }

        if (!IpValidationHelper.ValidateModifiableTarget(parsed!, out string policyError))
        {
            return new SwitchRouteResult { Success = false, Message = policyError };
        }

        var targetAdapter = request.TargetAdapter;
        if (!targetAdapter.IsUp)
        {
            return new SwitchRouteResult
            {
                Success = false,
                Message = $"目标出口「{targetAdapter.Name}」当前处于离线状态，无法切换到该出口。"
            };
        }

        // 解析下一跳网关（优先使用高级自定义网关，否则使用网卡智能推导值）
        string nextHopText = string.IsNullOrWhiteSpace(request.CustomNextHop)
            ? targetAdapter.RecommendedNextHop
            : request.CustomNextHop.Trim();

        if (!IpValidationHelper.TryParseStrictIpv4(nextHopText, out var nextHopIp))
        {
            return new SwitchRouteResult
            {
                Success = false,
                Message = $"下一跳网关地址「{nextHopText}」不是有效的 IPv4 地址。"
            };
        }

        var routesBefore = _backend.GetIpv4Routes();
        var adaptersBefore = _backend.GetAdapters(routesBefore);

        // 安全防呆：防止把物理网卡默认网关自身改指到另一张网卡导致断网
        string targetNetText = parsed!.NetworkAddress.ToString();
        if (parsed.PrefixLength == 32)
        {
            var gatewayOwner = adaptersBefore.FirstOrDefault(a =>
                a.InterfaceLuid != targetAdapter.InterfaceLuid &&
                a.Gateways.Any(g => string.Equals(g, targetNetText, StringComparison.OrdinalIgnoreCase)));

            if (gatewayOwner != null)
            {
                return new SwitchRouteResult
                {
                    Success = false,
                    Message = $"安全拦截：{targetNetText} 是网卡「{gatewayOwner.Name}」的本地默认网关，将其强制改道到「{targetAdapter.Name}」可能导致局域网/外网失联。"
                };
            }
        }

        string? warning = null;
        if (targetAdapter.Kind == EgressAdapterKind.Physical &&
            nextHopIp!.Equals(IPAddress.Any) &&
            !IpValidationHelper.IsInSameSubnet(targetNetText, targetAdapter.Ipv4Address, targetAdapter.PrefixLength))
        {
            warning = $"注意：物理网卡「{targetAdapter.Name}」未检测到 IPv4 默认网关，当前以 On-Link (0.0.0.0) 写入；若目标不在同一局域网，请在高级选项中填写网关 IP。";
        }

        var beforeLookup = LookupIp(request.TargetInput, recordHistory: false);

        // 查找同前缀（例如都是 /32）的已有路由，避免旧规则残留或压制新出口
        var samePrefixRoutes = routesBefore
            .Where(r => string.Equals(r.DestinationPrefix, targetNetText, StringComparison.OrdinalIgnoreCase) &&
                        r.PrefixLength == parsed.PrefixLength)
            .ToList();

        var existingManagedRule = _ruleStore.FindRuleByDestination(targetNetText, parsed.PrefixLength);

        foreach (var oldRoute in samePrefixRoutes)
        {
            bool sameTargetAndHop = oldRoute.InterfaceLuid == targetAdapter.InterfaceLuid &&
                                    string.Equals(oldRoute.NextHop, nextHopIp!.ToString(), StringComparison.OrdinalIgnoreCase);
            if (sameTargetAndHop)
            {
                continue;
            }

            bool ownedByUs = existingManagedRule != null &&
                             (oldRoute.InterfaceLuid == existingManagedRule.AdapterLuid ||
                              string.Equals(oldRoute.AdapterName, existingManagedRule.AdapterName, StringComparison.OrdinalIgnoreCase));

            if (ownedByUs || request.ReplaceCompetingSamePrefixRoutes)
            {
                if (IPAddress.TryParse(oldRoute.NextHop, out var oldNextHop))
                {
                    _backend.DeleteIpv4Route(
                        oldRoute.InterfaceLuid,
                        oldRoute.InterfaceIndex,
                        parsed.NetworkAddress,
                        parsed.PrefixLength,
                        oldNextHop);
                }
            }
        }

        uint metricToUse = request.CustomMetric ?? 1;
        uint writeStatus = _backend.CreateOrUpdateIpv4Route(
            targetAdapter.InterfaceLuid,
            targetAdapter.InterfaceIndex,
            parsed.NetworkAddress,
            parsed.PrefixLength,
            nextHopIp!,
            metricToUse);

        if (writeStatus != NativeConstants.NO_ERROR)
        {
            return new SwitchRouteResult
            {
                Success = false,
                Message = $"写入路由失败：{IpHlpApiNative.FormatWin32Error(writeStatus)}",
                Before = beforeLookup
            };
        }

        // 若勾选同步系统持久路由（仅对带真实网关的物理/桥接网卡执行）
        bool syncedPersistent = false;
        if (request.SyncWindowsPersistentStore)
        {
            if (targetAdapter.Kind == EgressAdapterKind.VpnOrTunnel || nextHopIp!.Equals(IPAddress.Any))
            {
                warning = AppendWarning(warning,
                    "VPN/TUN 虚拟网卡不支持 Windows 原生 route -p 持久绑定，已保存在本工具 rules.json 中，重启/重连后可一键恢复。");
            }
            else if (_backend.TryAddWindowsPersistentRoute(
                         parsed.NetworkAddress,
                         parsed.PrefixLength,
                         nextHopIp,
                         metricToUse,
                         targetAdapter.InterfaceIndex,
                         out string persistErr))
            {
                syncedPersistent = true;
            }
            else
            {
                warning = AppendWarning(warning, $"系统持久路由同步未成功（活动路由已生效）：{persistErr}");
            }
        }

        ManagedRule? savedRule = null;
        if (request.SaveToRuleStore)
        {
            savedRule = new ManagedRule
            {
                DestinationIp = targetNetText,
                PrefixLength = parsed.PrefixLength,
                AdapterLuid = targetAdapter.InterfaceLuid,
                AdapterName = targetAdapter.Name,
                AdapterDescription = targetAdapter.Description,
                AdapterKind = targetAdapter.Kind,
                NextHop = nextHopIp!.ToString(),
                Metric = metricToUse,
                SyncWindowsPersistentStore = syncedPersistent,
                Note = request.Note?.Trim() ?? string.Empty
            };
            _ruleStore.UpsertRule(savedRule);
        }

        // 写入后立即调用 GetBestRoute2 复核是否真的切换到目标出口
        var afterLookup = LookupIp(request.TargetInput, recordHistory: true);
        bool verified = afterLookup.Success && afterLookup.InterfaceLuid == targetAdapter.InterfaceLuid;

        string message;
        if (verified)
        {
            string beforeName = beforeLookup.Adapter?.Name ?? $"IF #{beforeLookup.InterfaceIndex}";
            message = beforeLookup.Success && beforeLookup.InterfaceLuid != targetAdapter.InterfaceLuid
                ? $"切换成功并已通过 GetBestRoute2 复核：{beforeName} ➔ {targetAdapter.Name}"
                : $"路由已写入并复核生效：目标 {parsed.Cidr} 当前走 {targetAdapter.Name}";
        }
        else
        {
            string actualName = afterLookup.Adapter?.Name ?? $"IF #{afterLookup.InterfaceIndex}";
            message = $"路由已写入，但 Windows 复核仍选择了「{actualName}」（命中 {afterLookup.MatchedCidr}，有效跃点 {afterLookup.EffectiveMetric}），可能存在更长前缀或更低接口跃点的竞争路由。";
            warning = AppendWarning(warning, "可尝试降低目标网卡的接口跃点数，或在系统路由表页检查是否存在更具体的竞争条目。");
        }

        return new SwitchRouteResult
        {
            Success = true,
            VerifiedEffective = verified,
            Message = message,
            WarningMessage = warning,
            Before = beforeLookup,
            After = afterLookup,
            SavedRule = savedRule
        };
    }

    public SwitchRouteResult DeleteRuleAndRestoreDefault(string destinationIp, byte prefixLength)
    {
        if (!IpValidationHelper.TryParseStrictIpv4(destinationIp, out var destAddr))
        {
            return new SwitchRouteResult { Success = false, Message = "目标 IPv4 地址格式无效。" };
        }

        var network = IpValidationHelper.ApplyPrefixMask(destAddr!, prefixLength);
        string networkStr = network.ToString();
        var rule = _ruleStore.FindRuleByDestination(networkStr, prefixLength);
        var routes = _backend.GetIpv4Routes();

        // 删除系统路由表中匹配的该前缀静态路由
        var matchedRoutes = routes
            .Where(r => string.Equals(r.DestinationPrefix, networkStr, StringComparison.OrdinalIgnoreCase) &&
                        r.PrefixLength == prefixLength)
            .ToList();

        int deletedCount = 0;
        uint lastError = NativeConstants.NO_ERROR;
        foreach (var r in matchedRoutes)
        {
            // 若存在受管规则，优先删与规则匹配的网卡；否则删除同前缀全部手动路由
            bool shouldDelete = rule == null ||
                                r.InterfaceLuid == rule.AdapterLuid ||
                                string.Equals(r.AdapterName, rule.AdapterName, StringComparison.OrdinalIgnoreCase) ||
                                r.Origin == NativeConstants.NL_ROUTE_ORIGIN_MANUAL;
            if (!shouldDelete) continue;

            if (IPAddress.TryParse(r.NextHop, out var hop))
            {
                uint status = _backend.DeleteIpv4Route(r.InterfaceLuid, r.InterfaceIndex, network, prefixLength, hop);
                if (status == NativeConstants.NO_ERROR)
                {
                    deletedCount++;
                }
                else
                {
                    lastError = status;
                }
            }
        }

        if (rule is { SyncWindowsPersistentStore: true } && IPAddress.TryParse(rule.NextHop, out var persistHop))
        {
            _backend.TryDeleteWindowsPersistentRoute(network, prefixLength, persistHop);
        }

        _ruleStore.RemoveRule(networkStr, prefixLength);

        var afterLookup = LookupIp($"{networkStr}/{prefixLength}", recordHistory: false);

        if (deletedCount == 0 && lastError != NativeConstants.NO_ERROR)
        {
            return new SwitchRouteResult
            {
                Success = false,
                Message = $"删除系统路由失败：{IpHlpApiNative.FormatWin32Error(lastError)}",
                After = afterLookup
            };
        }

        string restoredAdapter = afterLookup.Success
            ? (afterLookup.Adapter?.Name ?? $"IF #{afterLookup.InterfaceIndex}")
            : "未知";

        return new SwitchRouteResult
        {
            Success = true,
            VerifiedEffective = true,
            Message = $"已删除 {networkStr}/{prefixLength} 自定义路由，当前已恢复由「{restoredAdapter}」承接。",
            After = afterLookup
        };
    }

    public SwitchRouteResult ReapplyRule(ManagedRule rule)
    {
        var routes = _backend.GetIpv4Routes();
        var adapters = _backend.GetAdapters(routes);
        var resolvedAdapter = ResolveAdapterForRule(rule, adapters);

        if (resolvedAdapter == null || !resolvedAdapter.IsUp)
        {
            return new SwitchRouteResult
            {
                Success = false,
                Message = $"无法恢复 {rule.DestinationCidr}：出口网卡「{rule.AdapterName}」当前离线或未启动。"
            };
        }

        // VPN/TUN 重连后网关或 LUID 可能变化：若原网关非 0.0.0.0 且网卡新推导网关不同，自动采用新网关
        string nextHop = rule.NextHop;
        if (resolvedAdapter.Kind == EgressAdapterKind.VpnOrTunnel &&
            string.IsNullOrWhiteSpace(nextHop))
        {
            nextHop = resolvedAdapter.RecommendedNextHop;
        }
        else if (!resolvedAdapter.Gateways.Contains(nextHop) &&
                 resolvedAdapter.Kind == EgressAdapterKind.Physical &&
                 resolvedAdapter.RecommendedNextHop != "0.0.0.0")
        {
            nextHop = resolvedAdapter.RecommendedNextHop;
        }

        return SwitchRoute(new SwitchRouteRequest
        {
            TargetInput = rule.DestinationCidr,
            TargetAdapter = resolvedAdapter,
            CustomNextHop = nextHop,
            CustomMetric = rule.Metric,
            Note = rule.Note,
            SaveToRuleStore = true,
            SyncWindowsPersistentStore = rule.SyncWindowsPersistentStore,
            ReplaceCompetingSamePrefixRoutes = true
        });
    }

    public (int Restored, int Failed, List<string> Details) ReapplyAllInvalidRules()
    {
        var snapshot = GetSnapshot();
        int restored = 0;
        int failed = 0;
        var details = new List<string>();

        foreach (var rule in snapshot.ManagedRules.Where(r => r.Status != ManagedRuleStatus.Active))
        {
            var res = ReapplyRule(rule);
            if (res.Success && res.VerifiedEffective)
            {
                restored++;
                details.Add($"[成功] {rule.DestinationCidr} -> {rule.AdapterName}");
            }
            else
            {
                failed++;
                details.Add($"[失败] {rule.DestinationCidr}: {res.Message}");
            }
        }

        return (restored, failed, details);
    }

    public void ExportRules(string filePath) => _ruleStore.ExportToFile(filePath);

    public int ImportRules(string filePath) => _ruleStore.ImportFromFile(filePath);

    private void EvaluateRuleStatus(
        ManagedRule rule,
        IReadOnlyList<EgressAdapter> adapters,
        IReadOnlyList<RouteEntry> routes)
    {
        var adapter = ResolveAdapterForRule(rule, adapters);
        if (adapter == null || !adapter.IsUp)
        {
            rule.Status = ManagedRuleStatus.AdapterOffline;
            rule.StatusDetail = $"出口「{rule.AdapterName}」离线或未连接";
            return;
        }

        var matchingRoute = routes.FirstOrDefault(r =>
            string.Equals(r.DestinationPrefix, rule.DestinationIp, StringComparison.OrdinalIgnoreCase) &&
            r.PrefixLength == rule.PrefixLength &&
            r.InterfaceLuid == adapter.InterfaceLuid);

        if (matchingRoute == null)
        {
            rule.Status = ManagedRuleStatus.MissingInSystem;
            rule.StatusDetail = "系统路由表中未找到此条目（可能因重启或 VPN 重连丢失）";
            return;
        }

        // 检查是否被其他同前缀更低有效跃点路由压制
        var strongerCompetitor = routes.FirstOrDefault(r =>
            string.Equals(r.DestinationPrefix, rule.DestinationIp, StringComparison.OrdinalIgnoreCase) &&
            r.PrefixLength == rule.PrefixLength &&
            r.InterfaceLuid != adapter.InterfaceLuid &&
            r.EffectiveMetric < matchingRoute.EffectiveMetric);

        if (strongerCompetitor != null)
        {
            rule.Status = ManagedRuleStatus.Overridden;
            rule.StatusDetail = $"被 {strongerCompetitor.AdapterName}（跃点 {strongerCompetitor.EffectiveMetric}）压制";
            return;
        }

        rule.Status = ManagedRuleStatus.Active;
        rule.StatusDetail = $"正常生效（IF #{adapter.InterfaceIndex}，有效跃点 {matchingRoute.EffectiveMetric}）";
    }

    private static EgressAdapter? ResolveAdapterForRule(ManagedRule rule, IReadOnlyList<EgressAdapter> adapters)
    {
        // 1. 优先按 InterfaceLuid 精确匹配
        var byLuid = adapters.FirstOrDefault(a => a.InterfaceLuid == rule.AdapterLuid);
        if (byLuid != null) return byLuid;

        // 2. VPN/TUN 重建后 LUID 可能变动，退化按 友好名称 + 描述 匹配
        var byNameAndDesc = adapters.FirstOrDefault(a =>
            string.Equals(a.Name, rule.AdapterName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.Description, rule.AdapterDescription, StringComparison.OrdinalIgnoreCase));
        if (byNameAndDesc != null) return byNameAndDesc;

        // 3. 再退化按友好名称匹配
        return adapters.FirstOrDefault(a =>
            string.Equals(a.Name, rule.AdapterName, StringComparison.OrdinalIgnoreCase));
    }

    private static string AppendWarning(string? current, string addition) =>
        string.IsNullOrWhiteSpace(current) ? addition : $"{current}\n{addition}";
}

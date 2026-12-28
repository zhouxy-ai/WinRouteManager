using System.Text.Json.Serialization;

namespace WinRouteManager.Core.Models;

public enum ManagedRuleStatus
{
    /// <summary>系统路由表中存在且与规则完全一致。</summary>
    Active,

    /// <summary>目标网卡在线，但路由条目在系统表中已丢失（例如重启或 VPN 重连后被清空）。</summary>
    MissingInSystem,

    /// <summary>规则绑定的网卡当前离线或不存在（例如 VPN 尚未启动）。</summary>
    AdapterOffline,

    /// <summary>路由已写入，但被更高优先级（更低跃点）的其他同前缀路由压制。</summary>
    Overridden
}

/// <summary>
/// 本工具持久化管理的 IPv4 自定义出口规则（保存在本地 rules.json）。
/// 同时记录 InterfaceLuid、网卡名称与描述，以便在 VPN 虚拟网卡重启导致 InterfaceIndex 变化时仍能精准找回。
/// </summary>
public sealed class ManagedRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DestinationIp { get; set; } = string.Empty;
    public byte PrefixLength { get; set; } = 32;

    public ulong AdapterLuid { get; set; }
    public string AdapterName { get; set; } = string.Empty;
    public string AdapterDescription { get; set; } = string.Empty;
    public EgressAdapterKind AdapterKind { get; set; }

    /// <summary>写入路由时使用的下一跳网关（TUN 直连为 0.0.0.0）。</summary>
    public string NextHop { get; set; } = "0.0.0.0";

    /// <summary>写入的路由跃点数。</summary>
    public uint Metric { get; set; } = 1;

    /// <summary>是否尝试同步写入 Windows 持久路由（物理网卡适用）。</summary>
    public bool SyncWindowsPersistentStore { get; set; }

    public string Note { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public ManagedRuleStatus Status { get; set; } = ManagedRuleStatus.MissingInSystem;

    [JsonIgnore]
    public string StatusDetail { get; set; } = string.Empty;

    [JsonIgnore]
    public string DestinationCidr => $"{DestinationIp}/{PrefixLength}";

    [JsonIgnore]
    public string NextHopDisplay => NextHop == "0.0.0.0" ? "On-Link (0.0.0.0)" : NextHop;

    [JsonIgnore]
    public string StatusDisplay => Status switch
    {
        ManagedRuleStatus.Active => "已生效",
        ManagedRuleStatus.MissingInSystem => "已失效（可恢复）",
        ManagedRuleStatus.AdapterOffline => "出口离线",
        ManagedRuleStatus.Overridden => "被高优先路由压制",
        _ => "未知"
    };
}

/// <summary>
/// 执行修改出口操作后的详细结果（包含修改前后 GetBestRoute2 复核对比）。
/// </summary>
public sealed class SwitchRouteResult
{
    public bool Success { get; set; }
    public bool VerifiedEffective { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? WarningMessage { get; set; }
    public RouteLookupResult? Before { get; set; }
    public RouteLookupResult? After { get; set; }
    public ManagedRule? SavedRule { get; set; }
}

using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using WinRouteManager.Core.Helpers;
using WinRouteManager.Core.Models;
using WinRouteManager.Core.Services;

namespace WinRouteManager.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly RoutingService _routingService;
    private readonly NetworkMonitorService _networkMonitor;
    private List<RouteEntry> _allRoutesCache = new();

    public MainViewModel(RoutingService routingService, NetworkMonitorService networkMonitor)
    {
        _routingService = routingService;
        _networkMonitor = networkMonitor;
        _networkMonitor.NetworkOrRoutesChanged += OnNetworkOrRoutesChanged;
    }

    // ==================== 导航与全局状态 ====================
    [ObservableProperty] private int _selectedTabIndex;
    [ObservableProperty] private bool _isAdministrator;
    [ObservableProperty] private string _adminBadgeText = "管理员模式";
    [ObservableProperty] private string _statusBarText = "就绪";

    // ==================== 顶部概览 KPI ====================
    [ObservableProperty] private string _defaultEgressName = "未检测到默认出口";
    [ObservableProperty] private string _defaultEgressKind = string.Empty;
    [ObservableProperty] private string _defaultEgressHint = "请检查网络连接";
    [ObservableProperty] private string _onlineAdapterSummary = "0 个出口在线";
    [ObservableProperty] private string _onlineAdapterBreakdown = "0 物理网卡 · 0 VPN/TUN";
    [ObservableProperty] private string _ruleHealthSummary = "暂无自定义规则";
    [ObservableProperty] private string _ruleHealthSub = "添加规则后将在此实时监控状态";
    [ObservableProperty] private bool _hasInvalidRules;
    [ObservableProperty] private int _managedRulesCount;
    [ObservableProperty] private int _onlineAdaptersCount;

    // ==================== 首页：IP 查询与出口切换 ====================
    [ObservableProperty] private string _ipInputText = string.Empty;
    [ObservableProperty] private bool _hasLookupResult;
    [ObservableProperty] private RouteLookupResult? _lookupResult;
    [ObservableProperty] private string _lookupErrorText = string.Empty;
    [ObservableProperty] private string _resolvedDnsHint = string.Empty;

    [ObservableProperty] private EgressAdapter? _selectedTargetAdapter;
    [ObservableProperty] private string _customNextHopText = string.Empty;
    [ObservableProperty] private string _customMetricText = "1";
    [ObservableProperty] private string _ruleNoteText = string.Empty;
    [ObservableProperty] private bool _saveToRuleStore = true;
    [ObservableProperty] private bool _syncWindowsPersistentStore;
    [ObservableProperty] private bool _showAdvancedOptions;

    [ObservableProperty] private bool _canRestoreDefault;
    [ObservableProperty] private string _feedbackMessage = string.Empty;
    [ObservableProperty] private string _feedbackWarning = string.Empty;
    [ObservableProperty] private bool _feedbackIsError;

    // ==================== 路由表过滤 ====================
    [ObservableProperty] private string _routeSearchText = string.Empty;
    [ObservableProperty] private bool _onlyShowManagedRoutes;

    // ==================== 集合数据 ====================
    public ObservableCollection<EgressAdapter> Adapters { get; } = new();
    public ObservableCollection<EgressAdapter> OnlineAdapters { get; } = new();
    public ObservableCollection<ManagedRule> ManagedRules { get; } = new();
    public ObservableCollection<RouteEntry> FilteredRoutes { get; } = new();
    public ObservableCollection<string> RecentQueries { get; } = new();
    public ObservableCollection<string> ResolvedDnsIps { get; } = new();

    public void Initialize()
    {
        RefreshAll();
        _networkMonitor.Start();
    }

    partial void OnRouteSearchTextChanged(string value) => ApplyRouteFilter();

    partial void OnOnlyShowManagedRoutesChanged(bool value) => ApplyRouteFilter();

    partial void OnSelectedTargetAdapterChanged(EgressAdapter? value)
    {
        if (value != null && !ShowAdvancedOptions)
        {
            CustomNextHopText = value.RecommendedNextHop;
        }
    }

    [RelayCommand]
    private void SwitchTab(string? tabIndexStr)
    {
        if (int.TryParse(tabIndexStr, out int index))
        {
            SelectedTabIndex = index;
        }
    }

    [RelayCommand]
    public void RefreshAll()
    {
        var snapshot = _routingService.GetSnapshot();
        IsAdministrator = snapshot.IsAdministrator;
        AdminBadgeText = IsAdministrator ? "管理员模式" : "非管理员（只读）";

        // 顶部 KPI 更新
        if (snapshot.DefaultEgress != null)
        {
            DefaultEgressName = snapshot.DefaultEgress.Name;
            DefaultEgressKind = snapshot.DefaultEgress.KindDisplay;
            DefaultEgressHint = string.IsNullOrEmpty(snapshot.DefaultEgress.DefaultRouteHint)
                ? $"网关 {snapshot.DefaultEgress.NextHopDisplay}"
                : snapshot.DefaultEgress.DefaultRouteHint;
        }
        else
        {
            DefaultEgressName = "无默认公网出口";
            DefaultEgressKind = string.Empty;
            DefaultEgressHint = "未检测到 0.0.0.0 默认路由";
        }

        OnlineAdaptersCount = snapshot.OnlineAdapterCount;
        OnlineAdapterSummary = $"{snapshot.OnlineAdapterCount} 个出口在线";
        OnlineAdapterBreakdown = $"{snapshot.PhysicalOnlineCount} 物理网卡 · {snapshot.VpnOnlineCount} VPN/TUN";

        ManagedRulesCount = snapshot.ManagedRules.Count;
        HasInvalidRules = snapshot.InvalidRuleCount > 0;
        if (snapshot.ManagedRules.Count == 0)
        {
            RuleHealthSummary = "暂无自定义规则";
            RuleHealthSub = "在下方输入 IP 切换出口即可自动保存规则";
        }
        else if (snapshot.InvalidRuleCount > 0)
        {
            RuleHealthSummary = $"{snapshot.ActiveRuleCount} 生效 · {snapshot.InvalidRuleCount} 失效";
            RuleHealthSub = "部分规则因重启或 VPN 重连未生效，可点击一键恢复";
        }
        else
        {
            RuleHealthSummary = $"全部 {snapshot.ActiveRuleCount} 条正常生效";
            RuleHealthSub = "所有受管规则与系统路由表一致";
        }

        // 保存当前下拉选中的网卡 LUID，刷新后尽量保持选中
        ulong? prevSelectedLuid = SelectedTargetAdapter?.InterfaceLuid;

        Adapters.Clear();
        OnlineAdapters.Clear();
        foreach (var ad in snapshot.Adapters)
        {
            Adapters.Add(ad);
            if (ad.IsUp)
            {
                OnlineAdapters.Add(ad);
            }
        }

        if (prevSelectedLuid.HasValue)
        {
            SelectedTargetAdapter = OnlineAdapters.FirstOrDefault(a => a.InterfaceLuid == prevSelectedLuid.Value)
                                    ?? OnlineAdapters.FirstOrDefault();
        }
        else if (SelectedTargetAdapter == null)
        {
            SelectedTargetAdapter = OnlineAdapters.FirstOrDefault();
        }

        ManagedRules.Clear();
        foreach (var rule in snapshot.ManagedRules)
        {
            ManagedRules.Add(rule);
        }

        _allRoutesCache = snapshot.Routes.ToList();
        ApplyRouteFilter();

        ReloadRecentQueries();

        // 若当前已查询过某个 IP，同步复核其最新路由状态
        if (HasLookupResult && !string.IsNullOrWhiteSpace(IpInputText))
        {
            var refreshedLookup = _routingService.LookupIp(IpInputText, recordHistory: false);
            if (refreshedLookup.Success)
            {
                ApplyLookupResultToUi(refreshedLookup, preserveSelectedAdapter: true);
            }
        }

        StatusBarText = $"上次刷新：{DateTime.Now:HH:mm:ss} · 系统 IPv4 路由共 {_allRoutesCache.Count} 条";
    }

    [RelayCommand]
    private async Task QueryIpAsync()
    {
        LookupErrorText = string.Empty;
        FeedbackMessage = string.Empty;
        FeedbackWarning = string.Empty;
        ResolvedDnsHint = string.Empty;
        ResolvedDnsIps.Clear();

        string input = (IpInputText ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            LookupErrorText = "请输入 IPv4 地址（例如 8.8.8.8 或 10.20.0.0/16），或输入域名按回车自动解析。";
            HasLookupResult = false;
            return;
        }

        // 若用户输入的是域名（非纯 IPv4/CIDR），自动尝试 DNS 解析出 IPv4 供选择
        if (!IpValidationHelper.TryParseIpv4Target(input, out _, out string parseError))
        {
            if (!input.Contains(':') && input.Contains('.') && !input.Contains('/'))
            {
                bool resolved = await TryResolveHostnameAsync(input);
                if (resolved)
                {
                    return;
                }
            }

            LookupErrorText = parseError;
            HasLookupResult = false;
            return;
        }

        ExecuteIpv4Lookup(input);
    }

    [RelayCommand]
    private void QuerySpecificIp(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return;
        IpInputText = ip.Trim();
        LookupErrorText = string.Empty;
        FeedbackMessage = string.Empty;
        FeedbackWarning = string.Empty;
        ExecuteIpv4Lookup(IpInputText);
    }

    private void ExecuteIpv4Lookup(string input)
    {
        var result = _routingService.LookupIp(input, recordHistory: true);
        if (!result.Success)
        {
            HasLookupResult = false;
            LookupErrorText = result.ErrorMessage;
            return;
        }

        ApplyLookupResultToUi(result, preserveSelectedAdapter: false);
        ReloadRecentQueries();
        StatusBarText = $"已查询 {result.TargetIp}：当前出口为 {result.Adapter?.Name ?? $"IF #{result.InterfaceIndex}"}";
    }

    private void ApplyLookupResultToUi(RouteLookupResult result, bool preserveSelectedAdapter)
    {
        LookupResult = result;
        HasLookupResult = true;
        CanRestoreDefault = result.HasExactHostRoute || result.MatchedManagedRule != null;

        if (!preserveSelectedAdapter)
        {
            SelectedTargetAdapter = OnlineAdapters.FirstOrDefault(a => a.InterfaceLuid == result.InterfaceLuid)
                                    ?? OnlineAdapters.FirstOrDefault();

            if (SelectedTargetAdapter != null)
            {
                CustomNextHopText = SelectedTargetAdapter.RecommendedNextHop;
            }

            RuleNoteText = result.MatchedManagedRule?.Note ?? string.Empty;
            CustomMetricText = (result.MatchedManagedRule?.Metric ?? 1).ToString();
            SyncWindowsPersistentStore = result.MatchedManagedRule?.SyncWindowsPersistentStore ?? false;
        }
    }

    [RelayCommand]
    private void ApplySwitch()
    {
        FeedbackMessage = string.Empty;
        FeedbackWarning = string.Empty;
        FeedbackIsError = false;

        if (SelectedTargetAdapter == null)
        {
            FeedbackIsError = true;
            FeedbackMessage = "请先选择一个在线的目标出口网卡。";
            return;
        }

        uint? customMetric = null;
        if (ShowAdvancedOptions && !string.IsNullOrWhiteSpace(CustomMetricText))
        {
            if (!uint.TryParse(CustomMetricText.Trim(), out uint parsedMetric))
            {
                FeedbackIsError = true;
                FeedbackMessage = "自定义跃点数必须是非负整数（推荐 1）。";
                return;
            }
            customMetric = parsedMetric;
        }

        var result = _routingService.SwitchRoute(new SwitchRouteRequest
        {
            TargetInput = IpInputText,
            TargetAdapter = SelectedTargetAdapter,
            CustomNextHop = ShowAdvancedOptions ? CustomNextHopText : null,
            CustomMetric = customMetric,
            Note = RuleNoteText,
            SaveToRuleStore = SaveToRuleStore,
            SyncWindowsPersistentStore = SyncWindowsPersistentStore,
            ReplaceCompetingSamePrefixRoutes = true
        });

        FeedbackIsError = !result.Success || !result.VerifiedEffective;
        FeedbackMessage = result.Message;
        FeedbackWarning = result.WarningMessage ?? string.Empty;

        RefreshAll();
        if (result.After is { Success: true })
        {
            ApplyLookupResultToUi(result.After, preserveSelectedAdapter: true);
        }
    }

    [RelayCommand]
    private void RestoreCurrentTargetDefault()
    {
        if (!IpValidationHelper.TryParseIpv4Target(IpInputText, out var parsed, out string err))
        {
            FeedbackIsError = true;
            FeedbackMessage = err;
            return;
        }

        var result = _routingService.DeleteRuleAndRestoreDefault(
            parsed!.NetworkAddress.ToString(),
            parsed.PrefixLength);

        FeedbackIsError = !result.Success;
        FeedbackMessage = result.Message;
        FeedbackWarning = string.Empty;

        RefreshAll();
        if (result.After is { Success: true })
        {
            ApplyLookupResultToUi(result.After, preserveSelectedAdapter: false);
        }
    }

    [RelayCommand]
    private void InspectRule(ManagedRule? rule)
    {
        if (rule == null) return;
        SelectedTabIndex = 0;
        string target = rule.PrefixLength == 32 ? rule.DestinationIp : rule.DestinationCidr;
        QuerySpecificIp(target);
    }

    [RelayCommand]
    private void ReapplyRule(ManagedRule? rule)
    {
        if (rule == null) return;
        var res = _routingService.ReapplyRule(rule);
        StatusBarText = res.Message;
        RefreshAll();
    }

    [RelayCommand]
    private void DeleteRule(ManagedRule? rule)
    {
        if (rule == null) return;
        var res = _routingService.DeleteRuleAndRestoreDefault(rule.DestinationIp, rule.PrefixLength);
        StatusBarText = res.Message;
        RefreshAll();
    }

    [RelayCommand]
    private void ReapplyAllInvalidRules()
    {
        var (restored, failed, _) = _routingService.ReapplyAllInvalidRules();
        RefreshAll();
        StatusBarText = failed == 0
            ? $"已成功恢复 {restored} 条失效规则。"
            : $"已恢复 {restored} 条规则，{failed} 条失败（对应出口可能仍处于离线状态）。";
    }

    [RelayCommand]
    private void ExportRules()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出自定义路由规则",
            Filter = "JSON 规则文件 (*.json)|*.json",
            FileName = $"winroute-rules-{DateTime.Now:yyyyMMdd}.json"
        };

        if (dialog.ShowDialog() == true)
        {
            _routingService.ExportRules(dialog.FileName);
            StatusBarText = $"已导出规则至：{dialog.FileName}";
        }
    }

    [RelayCommand]
    private void ImportRules()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入自定义路由规则",
            Filter = "JSON 规则文件 (*.json)|*.json"
        };

        if (dialog.ShowDialog() == true)
        {
            int count = _routingService.ImportRules(dialog.FileName);
            RefreshAll();
            StatusBarText = $"已导入 {count} 条规则（可点击「一键恢复」将其写入当前系统路由表）。";
        }
    }

    private async Task<bool> TryResolveHostnameAsync(string hostname)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(hostname);
            var ipv4s = addresses
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString())
                .Distinct()
                .ToList();

            if (ipv4s.Count == 0)
            {
                return false;
            }

            foreach (var ip in ipv4s)
            {
                ResolvedDnsIps.Add(ip);
            }

            ResolvedDnsHint = $"已解析域名「{hostname}」得到 {ipv4s.Count} 个 IPv4，已自动查询首个地址：";
            IpInputText = ipv4s[0];
            ExecuteIpv4Lookup(ipv4s[0]);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ReloadRecentQueries()
    {
        RecentQueries.Clear();
        foreach (var q in _routingService.GetRecentQueries())
        {
            RecentQueries.Add(q);
        }
    }

    private void ApplyRouteFilter()
    {
        string keyword = (RouteSearchText ?? string.Empty).Trim();
        FilteredRoutes.Clear();

        IEnumerable<RouteEntry> query = _allRoutesCache;
        if (OnlyShowManagedRoutes)
        {
            query = query.Where(r => r.IsManagedByApp);
        }

        if (!string.IsNullOrEmpty(keyword))
        {
            query = query.Where(r =>
                r.DestinationCidr.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.NextHop.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.AdapterName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.SourceTag.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var r in query
                     .OrderByDescending(r => r.IsManagedByApp)
                     .ThenByDescending(r => r.PrefixLength)
                     .ThenBy(r => r.EffectiveMetric))
        {
            FilteredRoutes.Add(r);
        }
    }

    private void OnNetworkOrRoutesChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(RefreshAll);
    }
}

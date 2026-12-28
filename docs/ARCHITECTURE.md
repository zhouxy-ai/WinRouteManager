# Architecture Overview — WinRouteManager

本文档描述 `WinRouteManager` 的分层架构、核心数据流以及新增功能的推荐扩展点。

## 1. 分层架构

```mermaid
flowchart TD
    subgraph UI["WinRouteManager.App (WPF + WPF-UI 4.3.0, net10.0-windows)"]
        MW["MainWindow.xaml (4 页 Fluent 界面)"]
        VM["MainViewModel (CommunityToolkit.Mvvm)"]
        MF["app.manifest (requireAdministrator UAC)"]
    end

    subgraph CORE["WinRouteManager.Core (纯 C#, net10.0)"]
        RS["RoutingService (查出口/改出口/复核/恢复/防呆)"]
        AC["AdapterClassifier (物理 & VPN/TUN 分类与网关推导)"]
        IP["IpValidationHelper (IPv4/CIDR 掩码校验)"]
        ST["RuleStoreService (%LocalAppData%\\WinRouteManager\\rules.json)"]
        NM["NetworkMonitorService (NotifyRouteChange2 防抖监听)"]
        IB["IRoutingBackend (后端抽象接口)"]
        WB["WindowsRoutingBackend (Win32 实现)"]
        NA["IpHlpApiNative + NativeStructs (iphlpapi.dll P/Invoke)"]
    end

    subgraph OS["Windows 11 网络协议栈"]
        IPHLP["iphlpapi.dll (GetBestRoute2 / Create·Set·DeleteIpForwardEntry2)"]
        NETIF["NetworkInterface / IP Helper"]
    end

    MW <--> VM
    VM --> RS
    VM --> NM
    RS --> IP
    RS --> ST
    RS --> IB
    IB -.-> WB
    WB --> AC
    WB --> NA
    NA --> IPHLP
    WB --> NETIF
    NM --> NA
```

## 2. 核心业务流

### 2.1 程序启动流程
1. Windows 读取 `app.manifest` 弹出一次 UAC，以管理员权限启动进程。
2. `App.OnStartup` 组装 `WindowsRoutingBackend`、`RuleStoreService`、`RoutingService`、`NetworkMonitorService` 和 `MainViewModel`。
3. `MainWindow_Loaded` 调用 `MainViewModel.Initialize()` 并把焦点设置到 `IpInputBox`：
   - 调用 `RoutingService.GetSnapshot()` 读取活动 IPv4 路由表、识别物理与 VPN/TUN 网卡、探测默认出口（`1.1.1.1` 的 `GetBestRoute2` 结果）、核对本地 `rules.json` 中每条规则的实时状态（`Active` / `MissingInSystem` / `AdapterOffline` / `Overridden`）。
   - 启动 `NetworkMonitorService`，监听 `NotifyRouteChange2(AF_INET)` 和 `NetworkChange` 事件（700ms 防抖）。

### 2.2 输入 IP 查询与切换闭环
```mermaid
sequenceDiagram
    actor User as 用户
    participant VM as MainViewModel
    participant RS as RoutingService
    participant API as Windows iphlpapi.dll
    participant Store as RuleStoreService

    User->>VM: 输入 IPv4 / CIDR / 域名并回车
    VM->>RS: LookupIp(input)
    RS->>API: GetBestRoute2(destIp)
    API-->>RS: InterfaceLuid, NextHop, BestSourceIp, MatchedPrefix, Metric
    RS-->>VM: RouteLookupResult（展示当前走线与出口卡片）

    User->>VM: 选择新出口（物理或 VPN/TUN）并点击「应用切换」
    VM->>RS: SwitchRoute(request)
    RS->>RS: 安全校验（非 0.0.0.0/0、非离线、非他人默认网关）
    RS->>API: 清理旧同前缀竞争路由 -> CreateIpForwardEntry2 / SetIpForwardEntry2
    RS->>Store: UpsertRule (记录 LUID + 名称 + 描述 + 网关 + 备注)
    RS->>API: 再次调用 GetBestRoute2(destIp) 复核
    API-->>RS: 实际生效出口
    RS-->>VM: SwitchRouteResult (Before / After / VerifiedEffective / Warning)
```

### 2.3 VPN / 代理 TUN 重连恢复机制
- Wintun / WireGuard / Clash TUN 断开重连后，系统会清空绑在该接口上的活动路由，且新创建的虚拟网卡可能分配全新的 `InterfaceIndex` 或 `InterfaceLuid`。
- `RoutingService.ResolveAdapterForRule` 按以下顺序重新定位目标网卡：
  1. `InterfaceLuid` 精确匹配；
  2. `AdapterName` + `AdapterDescription` 匹配；
  3. `AdapterName` 匹配。
- 重新应用时自动更新 `rules.json` 中的最新 `LUID` 和网关，保证规则持续可用。

## 3. 测试策略

- `WinRouteManager.Tests` 不依赖真实 Windows 路由表修改权限：
  - `NativeAndValidationTests`：校验 4 个 Win32 结构体精确字节长度、IPv4 字节序往返、CIDR 归零、危险地址拦截与网卡分类规则。
  - `RoutingServiceTests`：通过 `FakeRoutingBackend` 实现真实的最长前缀匹配（LPM）+ 有效跃点选路，完整模拟 VPN `0.0.0.0/1` 全局接管下切回物理直连、还原默认、VPN 重连换新 LUID 恢复以及防呆安全拦截。

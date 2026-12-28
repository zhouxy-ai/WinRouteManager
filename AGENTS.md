# AGENTS.md — WinRouteManager AI 开发接手指南

本文件为后续接手本项目的 AI 编程助手与开发者提供核心上下文、架构约束、不可破坏的底层不变量及标准构建验证流程。

## 1. 项目定位与当前范围

- **目标平台**：Windows 11 (x64)
- **核心功能**：多网络出口场景下的 **IPv4** 路由管理桌面 GUI 程序。
  - 同时支持 **物理网卡**（以太网、Wi-Fi）与 **VPN / 代理虚拟网卡**（WireGuard、Tailscale、Clash/Mihomo TUN、Sing-box TUN、OpenVPN、PPPoE 等）。
  - 输入 IPv4（或 CIDR、域名自动解析 IPv4）实时查询 Windows 内核选出的本地出口，并支持一键修改出口、写入后复核、恢复默认、规则持久化与 VPN 重连后一键恢复。
- **技术栈**：C# / **.NET 10 (LTS)** + **WPF** + **`WPF-UI` (4.3.0)** + **`CommunityToolkit.Mvvm` (8.4.0)** + **xUnit**。
- **权限模型（方案 A）**：`src/WinRouteManager.App/app.manifest` 声明 `requireAdministrator`，启动即通过 UAC 提权一次。
- **协议边界**：当前版本专注 **IPv4**（`IpValidationHelper` 明确拦截 IPv6 并给出友好提示）。

## 2. 仓库目录与工程分层

```text
WinRouteManager/
├── WinRouteManager.sln
├── AGENTS.md                        # 本文件（AI 唯一事实来源）
├── CLAUDE.md                        # 指向 AGENTS.md 的兼容入口
├── docs/ARCHITECTURE.md             # 架构图、数据流与扩展指南
├── .github/workflows/release.yml    # Windows 原生构建、测试并发布 GitHub Release EXE
└── src/
    ├── WinRouteManager.Core/        # 核心路由引擎（TargetFramework: net10.0，无 UI 依赖）
    │   ├── Native/                  # iphlpapi.dll P/Invoke 与精确内存对齐结构体
    │   ├── Models/                  # EgressAdapter / RouteEntry / RouteLookupResult / ManagedRule
    │   ├── Helpers/                 # IpValidationHelper (IPv4/CIDR 校验与掩码归零)
    │   └── Services/                # AdapterClassifier / IRoutingBackend / WindowsRoutingBackend
    │                                # RoutingService / RuleStoreService / NetworkMonitorService
    ├── WinRouteManager.App/         # WPF 桌面端（net10.0-windows + EnableWindowsTargeting=true）
    │   ├── app.manifest             # UAC requireAdministrator + PerMonitorV2 DPI
    │   ├── Converters/              # 值转换器
    │   ├── ViewModels/              # MainViewModel (CommunityToolkit.Mvvm)
    │   └── MainWindow.xaml(.cs)     # Win11 Fluent 4 页主界面
    └── WinRouteManager.Tests/       # xUnit 单元测试（使用 FakeRoutingBackend 模拟 Windows LPM 路由表）
```

> **重要设计原则**：保持 `WinRouteManager.Core` 目标框架为 `net10.0`（而非 `net10.0-windows`），并通过 `IRoutingBackend` 隔离所有 Win32 调用，从而保证在 Linux CI / 开发容器与 Windows 本机上都可以直接运行全部单元测试和交叉编译检查。

## 3. 常用命令（构建 / 测试 / 发版）

```bash
# 完整编译（在 Linux 下因 EnableWindowsTargeting=true 也可验证 WPF XAML 编译）
dotnet build WinRouteManager.sln -c Release

# 运行全部单元测试
dotnet test WinRouteManager.sln -c Release --verbosity normal
```

在 Windows 上本地打包单文件绿色 EXE：
```powershell
dotnet publish src\WinRouteManager.App\WinRouteManager.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish\win-x64
```

通过 GitHub Actions 自动打包并发布 Release：
- 推送 `v*` 标签（例如 `git tag v1.1.0 && git push origin v1.1.0`），或在 GitHub Actions 手动运行 `Build & Release Windows EXE`。

## 4. 关键不变量与避坑红线（修改代码前必读）

### 4.1 `iphlpapi.dll` 结构体精确字节布局（严禁随意改动）
位于 `src/WinRouteManager.Core/Native/NativeStructs.cs` 和 `IpHlpApiNative.cs`：
- `SOCKADDR_INET` = **28 字节**（4 字节对齐）
- `IP_ADDRESS_PREFIX` = **32 字节**
- `MIB_IPFORWARD_ROW2` = **104 字节**（8 字节对齐，因首字段 `NET_LUID` 为 `ulong`）
- `MIB_IPINTERFACE_ROW` = **176 字节**（8 字节对齐）
- `MIB_IPFORWARD_TABLE2` 中 `Table[0]` 起始偏移为 **8 字节**（4 字节 `NumEntries` + 4 字节对齐填充，**不是 4**）。
- Win32 `BOOLEAN` 必须声明为 `byte`（1 字节），禁止在 `Sequential` 结构体中直接写无特性修饰的 C# `bool`。
- 任何修改都必须通过 `NativeAndValidationTests.NativeStructs_ShouldMatchWindowsNetioapiExactByteSizes`。

### 4.2 物理网卡 vs VPN/代理 TUN 虚拟网卡差异
- **物理网卡 / 二层桥接网卡**：写入静态路由时 `NextHop` 必须为真实网关 IP（如 `192.168.1.1`），否则系统无法发 ARP。
- **三层 VPN / 代理 TUN（Wintun / WireGuard / Tailscale / Clash·Mihomo / Sing-box / PPP）**：通常无网关或为点对点隧道，`AdapterClassifier.ResolveRecommendedNextHop` 推导为 `0.0.0.0`（On-Link）并严格绑定 `InterfaceLuid`。
- **切勿依赖 `route -p` 为 VPN/TUN 做持久化**：Windows 注册表 `PersistentRoutes` 不存接口索引，且 TUN 网卡开机时尚未创建。VPN/TUN 持久化必须依赖 `%LocalAppData%\WinRouteManager\rules.json`，按 `InterfaceLuid` ➔ `AdapterName + AdapterDescription` ➔ `AdapterName` 逐级匹配恢复。

### 4.3 路由修改安全守卫与写入复核
- 始终调用 `IpValidationHelper.ValidateModifiableTarget`：严禁修改 `0.0.0.0/0`、`127.0.0.0/8`、`>= 224.0.0.0` 及 `0.0.0.0/32`。
- 始终阻止切换到离线网卡，并阻止将某张物理网卡自身的默认网关 IP 改道到其他网卡。
- 每次 `CreateOrUpdateIpv4Route` 成功后，**必须**立即再次调用 `GetBestRoute2` 复核 `After.InterfaceLuid == TargetAdapter.InterfaceLuid`，如被更高优先级路由压制须明确提示原因。

### 4.4 非托管回调与线程安全
- `NetworkMonitorService._pinnedCallback` 必须保存为实例字段直到 `CancelMibChangeNotify2` 调用完成，防止 GC 回收委托导致进程崩溃。
- `NetworkMonitorService.NetworkOrRoutesChanged` 触发在后台线程池，UI 层（`MainViewModel`）必须通过 `Application.Current.Dispatcher.BeginInvoke` 切回 UI 线程刷新集合。

### 4.5 WPF-UI 4.x 与 GitHub Actions 注意事项
- 界面颜色优先使用 `WPF-UI` 动态主题画刷（`{DynamicResource CardBackgroundFillColorDefaultBrush}` 等），保持 `SystemThemeWatcher.Watch(this)` 自动适配 Win11 浅/深色模式。
- `.github/workflows/release.yml` 使用 `pwsh`：PowerShell here-string 结束符 `'@` 必须独占一行；检测 `gh` CLI 退出码请用 `$LASTEXITCODE`（不要用 `try/catch` 捕获外部命令退出码）。

## 5. 推荐的后续演进方向

若用户继续提出扩展需求，建议按以下方式接入：
1. **出口连通性测试（Ping / TCP）**：在 `Core/Services` 新增 `ConnectivityService`，通过绑定源 IP（`BestSourceIp`）或测试目标端口验证路由切换后是否真正可达。
2. **系统托盘 + VPN 重连自动恢复开关**：在 `App` 层引入托盘图标与设置项（存 `rules.json` 或 `settings.json`），在 `NetworkMonitorService` 触发刷新时可选自动调用 `RoutingService.ReapplyAllInvalidRules()`。
3. **IPv6 支持**：`NativeStructs.cs` 的 `SOCKADDR_INET` 已预留 28 字节完整空间，只需补充 `Ipv6Address` 16 字节字段、`AF_INET6` 解析、`GetIpForwardTable2(AF_INET6)` 及 UI 协议切换即可平滑扩展。
4. **Windows 任务计划开机自启 / 后台服务模式**：若用户希望免 UAC 弹窗或开机无感恢复路由，可新增独立 Windows Service 项目通过命名管道（校验调用方 ACL）封装 `WindowsRoutingBackend`。

## 6. 提交前检查清单

每次改动完成后，请确保：
1. `dotnet build WinRouteManager.sln -c Release` 为 **0 Error(s), 0 Warning(s)**；
2. `dotnet test WinRouteManager.sln -c Release` 全部测试通过；
3. 若新增了路由策略、边界校验或网卡分类规则，同步在 `WinRouteManager.Tests` 补充对应单元测试；
4. 若修改了架构、关键路径或工作流，同步更新本文件与 `docs/ARCHITECTURE.md`。

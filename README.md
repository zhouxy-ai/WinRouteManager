# WinRouteManager — Windows 11 IPv4 多出口路由管理工具

基于 **C# / .NET 10 (LTS) + WPF (`WPF-UI`)** 构建的 Windows 11 桌面路由管理程序，直接调用系统 `iphlpapi.dll` 原生接口，支持 **物理网卡（以太网 / Wi-Fi）** 与 **VPN / 代理虚拟网卡（WireGuard / Tailscale / Clash·Mihomo TUN / Sing-box TUN / OpenVPN / PPPoE）** 混合多出口场景。

## 核心能力

- **启动即提权（方案 A）**：通过 `app.manifest` 声明 `requireAdministrator`，启动时统一 UAC 提权一次，后续修改路由无反复弹窗。
- **启动首页总览**：一打开即可看到当前默认公网出口（含 VPN `/1` 接管识别）、所有在线物理与虚拟出口卡片、自定义规则健康状态与「一键恢复」入口，并自动聚焦 IPv4 查询框。
- **精准出口查询**：调用 Windows 原生 `GetBestRoute2` 实时获取本机源 IP、实际出口网卡、下一跳网关、命中路由前缀及有效跃点数（支持输入单 IP、CIDR 网段或域名自动解析 IPv4）。
- **物理 & VPN/TUN 智能切换与复核**：
  - 物理网卡自动填充真实 IPv4 网关；
  - VPN / TUN 点对点虚拟网卡自动采用 `0.0.0.0 (On-Link)` 并绑定 `InterfaceLuid`；
  - 写入 `/32` 或指定掩码路由后立即二次调用 `GetBestRoute2` 复核是否真正生效；
  - 内置防呆保护（拦截 `0.0.0.0/0`、回环、组播、离线出口以及本地默认网关改道）。
- **VPN 重连断线感知与一键恢复**：通过 `NotifyRouteChange2` 实时监听系统路由与网卡变化；本地规则（`%LocalAppData%\WinRouteManager\rules.json`）同时记录 `LUID` + 网卡名 + 描述，即使 VPN 重启换了新网卡索引也能一键精准恢复，支持 JSON 导入导出。

## 直接下载 EXE（GitHub Releases）

前往本仓库的 **Releases** 页面下载自动编译好的 Windows x64 单文件可执行程序：

- `WinRouteManager-vX.Y.Z-win-x64-standalone.exe`（**推荐**）：自包含绿色单文件，无需安装 .NET 10 运行时，双击 UAC 提权即可运行。
- `WinRouteManager-vX.Y.Z-win-x64-net10.exe`：轻量版，需本机已安装 .NET 10 Windows Desktop Runtime。

推送任意 `v*` 标签（如 `git tag v1.1.0 && git push origin v1.1.0`）或在 Actions 页面手动运行 **Build & Release Windows EXE** 即可自动编译测试并发布新版本。

## 编译与打包（Windows 11）

### 开发运行
```powershell
dotnet build WinRouteManager.sln
dotnet run --project src\WinRouteManager.App\WinRouteManager.App.csproj
```

### 打包为单文件绿色 EXE（目标机器无需安装 .NET 10 运行时）
```powershell
dotnet publish src\WinRouteManager.App\WinRouteManager.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish\win-x64
```

打包完成后，直接运行 `publish\win-x64\WinRouteManager.exe` 即可。

### 运行单元测试
```powershell
dotnet test WinRouteManager.sln
```

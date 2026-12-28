using System.Net.NetworkInformation;
using WinRouteManager.Core.Native;

namespace WinRouteManager.Core.Services;

/// <summary>
/// 监听 Windows IPv4 路由表变更（NotifyRouteChange2）与网卡地址变更，通过防抖机制通知 UI 自动刷新。
/// </summary>
public sealed class NetworkMonitorService : IDisposable
{
    private readonly TimeSpan _debounceInterval;
    private readonly object _timerLock = new();
    private Timer? _debounceTimer;
    private IntPtr _routeNotifyHandle = IntPtr.Zero;
    private IpHlpApiNative.RouteChangeCallback? _pinnedCallback;
    private bool _started;
    private bool _disposed;

    public event EventHandler? NetworkOrRoutesChanged;

    public NetworkMonitorService(int debounceMs = 600)
    {
        _debounceInterval = TimeSpan.FromMilliseconds(Math.Max(150, debounceMs));
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;

        NetworkChange.NetworkAddressChanged += OnDotNetNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnDotNetAvailabilityChanged;

        if (OperatingSystem.IsWindows())
        {
            try
            {
                // 保持委托引用，避免被 GC 回收导致非托管回调崩溃
                _pinnedCallback = OnNativeRouteChanged;
                uint status = IpHlpApiNative.NotifyRouteChange2(
                    NativeConstants.AF_INET,
                    _pinnedCallback,
                    IntPtr.Zero,
                    initialNotification: false,
                    out _routeNotifyHandle);

                if (status != NativeConstants.NO_ERROR)
                {
                    _routeNotifyHandle = IntPtr.Zero;
                }
            }
            catch
            {
                _routeNotifyHandle = IntPtr.Zero;
            }
        }
    }

    private void OnDotNetNetworkChanged(object? sender, EventArgs e) => ScheduleNotification();

    private void OnDotNetAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => ScheduleNotification();

    private void OnNativeRouteChanged(IntPtr callerContext, IntPtr row, MIB_NOTIFICATION_TYPE notificationType)
    {
        ScheduleNotification();
    }

    private void ScheduleNotification()
    {
        if (_disposed) return;

        lock (_timerLock)
        {
            if (_debounceTimer == null)
            {
                _debounceTimer = new Timer(_ =>
                {
                    if (!_disposed)
                    {
                        NetworkOrRoutesChanged?.Invoke(this, EventArgs.Empty);
                    }
                }, null, _debounceInterval, Timeout.InfiniteTimeSpan);
            }
            else
            {
                _debounceTimer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        NetworkChange.NetworkAddressChanged -= OnDotNetNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnDotNetAvailabilityChanged;

        if (_routeNotifyHandle != IntPtr.Zero && OperatingSystem.IsWindows())
        {
            try
            {
                IpHlpApiNative.CancelMibChangeNotify2(_routeNotifyHandle);
            }
            catch
            {
                // 忽略退出清理阶段异常
            }
            _routeNotifyHandle = IntPtr.Zero;
        }

        _pinnedCallback = null;

        lock (_timerLock)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
    }
}

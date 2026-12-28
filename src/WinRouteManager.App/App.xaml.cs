using System.Windows;
using WinRouteManager.App.ViewModels;
using WinRouteManager.Core.Services;

namespace WinRouteManager.App;

public partial class App : Application
{
    private NetworkMonitorService? _networkMonitor;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"程序发生未预期异常：\n{args.Exception.Message}",
                "WinRouteManager",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        var backend = new WindowsRoutingBackend();
        var ruleStore = new RuleStoreService();
        var routingService = new RoutingService(backend, ruleStore);
        _networkMonitor = new NetworkMonitorService(debounceMs: 700);

        var viewModel = new MainViewModel(routingService, _networkMonitor);
        var mainWindow = new MainWindow(viewModel);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _networkMonitor?.Dispose();
        base.OnExit(e);
    }
}

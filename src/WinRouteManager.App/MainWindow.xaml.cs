using System.Windows;
using WinRouteManager.App.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace WinRouteManager.App;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = _viewModel;

        InitializeComponent();

        // 自动跟随 Windows 11 系统浅色/深色主题
        SystemThemeWatcher.Watch(this);
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _viewModel.Initialize();

        // 启动即聚焦到 IP 输入框，打开即可直接输入 IP 回车查询
        IpInputBox.Focus();
    }
}

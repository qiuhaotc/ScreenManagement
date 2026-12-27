using System.ComponentModel;
using System.Windows;
using ScreenManagement.UI.ViewModels;

namespace ScreenManagement.UI.Views;

/// <summary>
/// 检查更新与自动安装窗口
/// </summary>
public partial class UpdateWindow : Window
{
    private readonly UpdateViewModel _viewModel;
    private bool _shuttingDownForInstall;

    public UpdateWindow(UpdateViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _viewModel.CloseRequested += OnCloseRequested;
        _viewModel.ShutdownRequested += OnShutdownRequested;

        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.StartCheckAsync();
    }

    private void OnCloseRequested(object? sender, EventArgs e)
    {
        Close();
    }

    private void OnShutdownRequested(object? sender, EventArgs e)
    {
        _shuttingDownForInstall = true;
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_shuttingDownForInstall && _viewModel.IsInstalling)
        {
            e.Cancel = true;
            return;
        }

        _viewModel.CloseRequested -= OnCloseRequested;
        _viewModel.ShutdownRequested -= OnShutdownRequested;
        _viewModel.Dispose();
        base.OnClosing(e);
    }
}

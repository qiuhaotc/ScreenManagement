using System.Windows;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.UI.Services;
using ScreenManagement.UI.ViewModels;

namespace ScreenManagement.UI.Views;

/// <summary>
/// 快捷键设置窗口
/// </summary>
public partial class HotkeySettingsWindow : Window
{
    private readonly HotkeySettingsViewModel _viewModel;
    private readonly IConfigService _configService;
    private readonly double _defaultWidth;
    private readonly double _defaultHeight;
    private WindowSizeConfig? _closingSize;
    private bool _prepared;

    public HotkeySettingsWindow(HotkeySettingsViewModel viewModel, IConfigService configService)
    {
        _viewModel = viewModel;
        _configService = configService;
        DataContext = viewModel;
        InitializeComponent();

        _defaultWidth = Width;
        _defaultHeight = Height;
        WindowSizePersistence.Apply(this, null, _defaultWidth, _defaultHeight);

        Loaded += async (_, _) => await PrepareAsync();
        Closing += (_, _) => _closingSize = WindowSizePersistence.Capture(this);
        Closed += async (_, _) => await SaveWindowSizeAsync();
    }

    /// <summary>在窗口显示前加载配置并恢复上次窗口大小，避免先显示默认尺寸再跳变</summary>
    public async Task PrepareAsync()
    {
        if (_prepared)
            return;

        await _viewModel.LoadCommand.ExecuteAsync(null);

        var config = await _configService.LoadAsync();
        WindowSizePersistence.Apply(this, config.HotkeySettingsWindowSize, _defaultWidth, _defaultHeight);
        _prepared = true;
    }

    private async Task SaveWindowSizeAsync()
    {
        try
        {
            var size = _closingSize ?? WindowSizePersistence.Capture(this);
            if (size == null)
                return;

            var config = await _configService.LoadAsync();
            config.HotkeySettingsWindowSize = size;
            await _configService.SaveAsync(config);
        }
        catch
        {
            // 窗口尺寸记忆失败不影响正常关闭
        }
    }
}

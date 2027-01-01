using System.Windows;
using System.Windows.Threading;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.UI.Services;
using ScreenManagement.UI.ViewModels;

namespace ScreenManagement.UI.Views;

/// <summary>亮度曲线管理与节律频率配置窗口</summary>
public partial class BrightnessCurveWindow : Window
{
    private readonly BrightnessCurveViewModel _viewModel;
    private readonly IConfigService _configService;
    private readonly DispatcherTimer _clockTimer;
    private readonly double _defaultWidth;
    private readonly double _defaultHeight;
    private WindowSizeConfig? _closingSize;
    private bool _prepared;

    public BrightnessCurveWindow(BrightnessCurveViewModel viewModel, IConfigService configService)
    {
        _viewModel = viewModel;
        _configService = configService;
        DataContext = viewModel;
        InitializeComponent();

        _defaultWidth = Width;
        _defaultHeight = Height;
        // 无历史上次尺寸时使用 XAML 默认大小，并在屏幕工作区较小时自动适配避免超出屏幕
        WindowSizePersistence.Apply(this, null, _defaultWidth, _defaultHeight);

        CurveCanvas.PointAddRequested += (mins, bri) => _viewModel.AddPointAt(mins, bri);
        CurveCanvas.PointRemoveRequested += pt => _viewModel.RemovePoint(pt);
        CurveCanvas.DragCompleted += () => _viewModel.SortCurrentCurvePoints();

        _viewModel.CloseRequested += saved =>
        {
            DialogResult = saved;
            Close();
        };

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _clockTimer.Tick += (_, _) => _viewModel.RefreshCurrentTime();

        Loaded += async (_, _) =>
        {
            await PrepareAsync();
            _clockTimer.Start();
        };

        Closing += (_, _) => _closingSize = WindowSizePersistence.Capture(this);
        Closed += async (_, _) =>
        {
            _clockTimer.Stop();
            await SaveWindowSizeAsync();
        };
    }

    /// <summary>在窗口显示前加载配置并恢复上次窗口大小，避免先显示默认尺寸再跳变</summary>
    public async Task PrepareAsync()
    {
        if (_prepared)
            return;

        await _viewModel.LoadAsync();

        var config = await _configService.LoadAsync();
        WindowSizePersistence.Apply(this, config.BrightnessCurveWindowSize, _defaultWidth, _defaultHeight);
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
            config.BrightnessCurveWindowSize = size;
            await _configService.SaveAsync(config);
        }
        catch
        {
            // 窗口尺寸记忆失败不影响正常关闭
        }
    }

    private void PointTime_LostFocus(object sender, RoutedEventArgs e)
    {
        _viewModel.SortCurrentCurvePoints();
    }
}

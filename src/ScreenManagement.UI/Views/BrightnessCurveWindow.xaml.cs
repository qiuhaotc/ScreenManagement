using System.Windows;
using System.Windows.Threading;
using ScreenManagement.UI.ViewModels;

namespace ScreenManagement.UI.Views;

/// <summary>亮度曲线管理与节律频率配置窗口</summary>
public partial class BrightnessCurveWindow : Window
{
    private readonly BrightnessCurveViewModel _viewModel;
    private readonly DispatcherTimer _clockTimer;

    public BrightnessCurveWindow(BrightnessCurveViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();

        // 若屏幕工作区较小（高 DPI 或小屏），自动适配工作区大小避免窗口超出屏幕
        var workArea = SystemParameters.WorkArea;
        if (workArea.Height > 0 && Height > workArea.Height - 24)
            Height = Math.Max(MinHeight, workArea.Height - 24);
        if (workArea.Width > 0 && Width > workArea.Width - 24)
            Width = Math.Max(MinWidth, workArea.Width - 24);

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
            await _viewModel.LoadAsync();
            _clockTimer.Start();
        };

        Closed += (_, _) => _clockTimer.Stop();
    }

    private void PointTime_LostFocus(object sender, RoutedEventArgs e)
    {
        _viewModel.SortCurrentCurvePoints();
    }
}

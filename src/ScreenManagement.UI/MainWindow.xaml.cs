using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Native;
using ScreenManagement.UI.Services;
using ScreenManagement.UI.ViewModels;

namespace ScreenManagement.UI;

/// <summary>
/// 主窗口 — 显示器状态和快捷切换
/// </summary>
public partial class MainWindow : Window
{
    private const int WM_HOTKEY = 0x0312;
    private const int DBT_DEVNODES_CHANGED = 0x0007;

    /// <summary>第二个实例通知第一个实例激活自身的自定义消息（WM_APP+1）</summary>
    internal const int WM_ACTIVATE_INSTANCE = 0x8001;

    private readonly IHotkeyService _hotkeyService;
    private readonly IConfigService _configService;
    private readonly IMonitorEnumerationService _monitorService;
    private readonly IDisplayService _displayService;
    private readonly IBrightnessSchedulerService _brightnessScheduler;
    private readonly TrayIconService _trayService;
    private readonly NotificationService _notificationService;
    private readonly double _defaultWidth;
    private readonly double _defaultHeight;
    private readonly DispatcherTimer _sizeSaveTimer;
    private WindowSizeConfig? _lastSavedSize;

    public MainWindow(
        MainViewModel viewModel,
        IHotkeyService hotkeyService,
        IConfigService configService,
        IMonitorEnumerationService monitorService,
        IDisplayService displayService,
        IBrightnessSchedulerService brightnessScheduler,
        TrayIconService trayService,
        NotificationService notificationService)
    {
        DataContext = viewModel;
        _hotkeyService = hotkeyService;
        _configService = configService;
        _monitorService = monitorService;
        _displayService = displayService;
        _brightnessScheduler = brightnessScheduler;
        _trayService = trayService;
        _notificationService = notificationService;

        InitializeComponent();

        _defaultWidth = Width;
        _defaultHeight = Height;
        WindowSizePersistence.Apply(this, null, _defaultWidth, _defaultHeight);

        _sizeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _sizeSaveTimer.Tick += (_, _) =>
        {
            _sizeSaveTimer.Stop();
            CaptureAndSaveWindowSize();
        };
        SizeChanged += (_, _) =>
        {
            if (!IsLoaded)
                return;

            _sizeSaveTimer.Stop();
            _sizeSaveTimer.Start();
        };

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        _monitorService.DisplaysChanged += OnDisplaysChanged;
        _displayService.DisplayModeChanged += OnDisplayModeChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    /// <summary>在启动显示前恢复上次主窗口大小（无记录时使用默认大小，并限制在工作区内）</summary>
    public void ApplySavedSize(WindowSizeConfig? saved)
    {
        WindowSizePersistence.Apply(this, saved, _defaultWidth, _defaultHeight);
        _lastSavedSize = WindowSizePersistence.Capture(this);
    }

    /// <summary>
    /// HWND 创建后（窗口显示前）初始化热键钩子，
    /// 由 App.xaml.cs 调用 EnsureHandle() 触发，即使窗口隐藏也能生效。
    /// </summary>
    protected override async void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;

        // 挂载 WM_HOTKEY 消息钩子
        if (HwndSource.FromHwnd(hwnd) is HwndSource source)
            source.AddHook(WndProc);

        _hotkeyService.Initialize(hwnd);
        _hotkeyService.HotkeyTriggered += OnHotkeyTriggered;

        var config = await _configService.LoadAsync();
        await _hotkeyService.RegisterAllAsync(config.HotkeyBindings, hwnd);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.RefreshDisplaysCommand.ExecuteAsync(null);
    }

    /// <summary>窗口消息钩子 — 处理 WM_HOTKEY、显示器热插拔/变更及单实例激活消息</summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            _hotkeyService.HandleHotkeyMessage(wParam.ToInt32());
            handled = true;
        }
        else if (msg == WM_ACTIVATE_INSTANCE)
        {
            // 由第二个实例发送，通过 WPF 自身渲染管线恢复窗口，避免直接 ShowWindow 导致的黑屏
            Show();
            WindowState = WindowState.Normal;
            Activate();
            handled = true;
        }
        else if (msg == NativeTypes.WM_DISPLAYCHANGE)
        {
            _brightnessScheduler.NotifyDisplayEnvironmentChanged();
        }
        else if (msg == NativeTypes.WM_DEVICECHANGE)
        {
            int evt = wParam.ToInt32();
            if (evt == NativeTypes.DBT_DEVICEARRIVAL ||
                evt == NativeTypes.DBT_DEVICEREMOVECOMPLETE ||
                evt == DBT_DEVNODES_CHANGED)
            {
                _brightnessScheduler.NotifyDisplayEnvironmentChanged();
            }
        }
        return IntPtr.Zero;
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _brightnessScheduler.NotifySystemPowerResume();
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 关闭窗口时隐藏而非退出（托盘运行），隐藏前记录窗口尺寸
        _sizeSaveTimer.Stop();
        CaptureAndSaveWindowSize();
        e.Cancel = true;
        Hide();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _sizeSaveTimer.Stop();
        CaptureAndSaveWindowSize();
        DetachSystemEvents();
    }

    private void CaptureAndSaveWindowSize()
    {
        var size = WindowSizePersistence.Capture(this);
        if (size == null)
            return;

        if (_lastSavedSize is { HasValidSize: true } last &&
            Math.Abs(last.Width - size.Width) < 0.5 &&
            Math.Abs(last.Height - size.Height) < 0.5)
        {
            return;
        }

        _lastSavedSize = size;
        _ = SaveWindowSizeAsync(size);
    }

    private async Task SaveWindowSizeAsync(WindowSizeConfig size)
    {
        try
        {
            var config = await _configService.LoadAsync();
            config.MainWindowSize = size;
            await _configService.SaveAsync(config);
        }
        catch
        {
            // 窗口尺寸记忆失败不影响正常使用
        }
    }

    internal void DetachSystemEvents()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    private void OnDisplaysChanged(object? sender, IReadOnlyList<ScreenManagement.Business.Models.DisplayInfo> displays)
    {
        Dispatcher.Invoke(async () =>
        {
            if (DataContext is MainViewModel vm)
                await vm.RefreshDisplaysCommand.ExecuteAsync(null);
        });
    }

    private void OnDisplayModeChanged(object? sender, ScreenManagement.Business.Models.DisplayMode mode)
    {
        _trayService.UpdateIcon(mode);
        _notificationService.ShowNotification(
            "显示模式已切换",
            $"当前模式: {GetModeName(mode)}");
    }

    private async void OnHotkeyTriggered(object? sender, HotkeyTriggeredEventArgs e)
    {
        var compositeService = ((App)System.Windows.Application.Current)
            .GetRequiredService<ICompositeActionService>();
        await compositeService.ExecuteAsync(e.Binding);
    }

    private static string GetModeName(ScreenManagement.Business.Models.DisplayMode mode) => mode switch
    {
        ScreenManagement.Business.Models.DisplayMode.Internal => "仅电脑屏幕",
        ScreenManagement.Business.Models.DisplayMode.Clone => "复制",
        ScreenManagement.Business.Models.DisplayMode.Extend => "扩展",
        ScreenManagement.Business.Models.DisplayMode.External => "仅第二屏幕",
        _ => "未知"
    };
}
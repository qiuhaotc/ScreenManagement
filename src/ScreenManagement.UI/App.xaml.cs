using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Services;
using ScreenManagement.UI.Services;
using ScreenManagement.UI.ViewModels;
using ScreenManagement.UI.Views;
using WpfApplication = System.Windows.Application;

namespace ScreenManagement.UI;

/// <summary>
/// WPF 应用入口，配置 DI 容器和启动流程
/// </summary>
public partial class App : System.Windows.Application
{
    private readonly IHost _host;
    private UpdateWindow? _activeUpdateWindow;

    public App()
    {
        var builder = Host.CreateApplicationBuilder();

        // ========== Business 层服务 ==========
        builder.Services.AddSingleton<IDisplayService, DisplayService>();
        builder.Services.AddSingleton<IHdrService, HdrService>();
        builder.Services.AddSingleton<IBrightnessService, BrightnessService>();
        builder.Services.AddSingleton<IHotkeyService, HotkeyService>();
        builder.Services.AddSingleton<IMonitorEnumerationService, MonitorEnumerationService>();
        builder.Services.AddSingleton<IConfigService, ConfigService>();
        builder.Services.AddSingleton<IAutostartService, AutostartService>();
        builder.Services.AddSingleton<IBrightnessSchedulerService, BrightnessSchedulerService>();
        builder.Services.AddSingleton<ICompositeActionService, CompositeActionService>();
        builder.Services.AddSingleton<IAppUpdateService, GitHubAppUpdateService>();

        // ========== UI 层服务 ==========
        builder.Services.AddSingleton<TrayIconService>();
        builder.Services.AddSingleton<NotificationService>();

        // ========== ViewModels ==========
        builder.Services.AddTransient<MainViewModel>();
        builder.Services.AddTransient<HotkeySettingsViewModel>();
        builder.Services.AddTransient<BrightnessCurveViewModel>();
        builder.Services.AddTransient<AboutViewModel>();
        builder.Services.AddTransient<UpdateViewModel>();

        // ========== Windows ==========
        builder.Services.AddTransient<MainWindow>();
        builder.Services.AddTransient<HotkeySettingsWindow>();
        builder.Services.AddTransient<BrightnessCurveWindow>();
        builder.Services.AddTransient<AboutWindow>();
        builder.Services.AddTransient<UpdateWindow>();

        // ========== 日志 ==========
        builder.Logging.AddDebug();
        builder.Logging.SetMinimumLevel(LogLevel.Information);

        _host = builder.Build();
    }

    /// <summary>从 DI 容器获取服务</summary>
    public T? GetService<T>() where T : class => _host.Services.GetService<T>();

    /// <summary>从 DI 容器获取必需服务</summary>
    public T GetRequiredService<T>() where T : class => _host.Services.GetRequiredService<T>();

    /// <summary>DI 容器</summary>
    public IServiceProvider Services => _host.Services;

    /// <summary>显示检查更新窗口（防止重复打开）</summary>
    public void ShowUpdateWindow(Window? owner = null, bool modal = false)
    {
        if (_activeUpdateWindow != null)
        {
            if (_activeUpdateWindow.WindowState == WindowState.Minimized)
                _activeUpdateWindow.WindowState = WindowState.Normal;
            _activeUpdateWindow.Activate();
            return;
        }

        var updateWindow = GetRequiredService<UpdateWindow>();
        var effectiveOwner = owner ?? (MainWindow is { IsVisible: true } ? MainWindow : null);
        if (effectiveOwner is { IsVisible: true })
        {
            updateWindow.Owner = effectiveOwner;
            updateWindow.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            updateWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            updateWindow.ShowInTaskbar = true;
        }

        _activeUpdateWindow = updateWindow;
        updateWindow.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeUpdateWindow, updateWindow))
                _activeUpdateWindow = null;
        };

        if (modal)
        {
            updateWindow.ShowDialog();
        }
        else
        {
            updateWindow.Show();
            updateWindow.Activate();
        }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        await _host.StartAsync();

        var args = Environment.GetCommandLineArgs();
        bool isUpdatedRestart = args.Any(a => a.Equals("--updated", StringComparison.OrdinalIgnoreCase));
        bool isAutostart = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        // 1. 单实例检查（更新后重启时允许短暂等待旧进程释放互斥锁）
        if (!await TryAcquireSingleInstanceAsync(waitForOldInstance: isUpdatedRestart))
        {
            ActivateExistingInstance();
            Shutdown();
            return;
        }

        // 2. 加载配置
        var configService = GetRequiredService<IConfigService>();
        var config = await configService.LoadAsync();

        // 3. 初始化系统托盘
        var trayService = GetRequiredService<TrayIconService>();
        trayService.Initialize(config);
        trayService.ShowWindowRequested += (s, e) =>
        {
            var window = MainWindow ?? GetRequiredService<MainWindow>();
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        };
        trayService.CheckUpdateRequested += (s, e) => ShowUpdateWindow();
        trayService.ExitRequested += (s, e) => Shutdown();

        // 4. 创建主窗口并触发 HWND（EnsureHandle 不显示窗口）以便热键注册生效
        var mainWindow = GetRequiredService<MainWindow>();
        mainWindow.ApplySavedSize(config.MainWindowSize);
        MainWindow = mainWindow;
        new System.Windows.Interop.WindowInteropHelper(mainWindow).EnsureHandle();

        // 5. 启动 24 小时亮度曲线后台节律调度服务（自动恢复持久化的曲线状态并同步）
        var brightnessScheduler = GetRequiredService<IBrightnessSchedulerService>();
        _ = brightnessScheduler.StartAsync();

        if (isUpdatedRestart)
        {
            var updateService = GetRequiredService<IAppUpdateService>();
            _ = Task.Run(() => updateService.CleanupStaleUpdateArtifacts());

            mainWindow.Show();
            mainWindow.WindowState = WindowState.Normal;
            mainWindow.Activate();
            trayService.ShowBalloon(
                "更新完成",
                $"Screen Management 已成功更新至 {updateService.GetCurrentVersionTag()}",
                System.Windows.Forms.ToolTipIcon.Info);
        }
        else if (!config.StartMinimized && !isAutostart)
        {
            mainWindow.Show();
        }
    }

    private static async Task<bool> TryAcquireSingleInstanceAsync(bool waitForOldInstance)
    {
        if (ScreenManagement.Business.Services.SingleInstance.TryAcquire())
            return true;

        if (!waitForOldInstance)
            return false;

        for (int i = 0; i < 25; i++)
        {
            await Task.Delay(200);
            if (ScreenManagement.Business.Services.SingleInstance.TryAcquire())
                return true;
        }

        return false;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        (MainWindow as MainWindow)?.DetachSystemEvents();
        GetService<IBrightnessSchedulerService>()?.Dispose();
        GetService<IBrightnessService>()?.Dispose();

        var hotkeyService = GetService<IHotkeyService>();
        hotkeyService?.UnregisterAll();

        GetService<TrayIconService>()?.Dispose();

        ScreenManagement.Business.Services.SingleInstance.Release();
        _host.Dispose();

        base.OnExit(e);
    }

    /// <summary>激活已运行的实例窗口</summary>
    private static void ActivateExistingInstance()
    {
        var handle = NativeHelper.FindWindow(null, "Screen Management");
        if (handle != IntPtr.Zero)
        {
            // 发送自定义消息让第一个实例通过 WPF 渲染管线恢复窗口，
            // 避免直接调用 ShowWindow 造成黑屏
            NativeHelper.SendMessage(handle, UI.MainWindow.WM_ACTIVATE_INSTANCE, IntPtr.Zero, IntPtr.Zero);
            NativeHelper.SetForegroundWindow(handle);
        }
    }
}

/// <summary>应用内使用的简化 P/Invoke 工具</summary>
internal static class NativeHelper
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    public static extern IntPtr FindWindow(string? lpClassName, string lpWindowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);
}

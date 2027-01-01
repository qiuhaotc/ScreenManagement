using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.UI.Views;

namespace ScreenManagement.UI.ViewModels;

/// <summary>
/// 主界面 ViewModel
/// </summary>
public partial class MainViewModel : ObservableObject
{
    [ObservableProperty] private DisplayMode _currentMode;
    [ObservableProperty] private ObservableCollection<DisplayCardViewModel> _displays = new();
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _autoStartEnabled;

    private readonly IDisplayService _displayService;
    private readonly IHdrService _hdrService;
    private readonly IMonitorEnumerationService _monitorService;
    private readonly IConfigService _configService;
    private readonly IHotkeyService _hotkeyService;
    private readonly IAutostartService _autostartService;
    private readonly IBrightnessService _brightnessService;
    private readonly IBrightnessSchedulerService _brightnessScheduler;

    public MainViewModel(
        IDisplayService displayService,
        IHdrService hdrService,
        IMonitorEnumerationService monitorService,
        IConfigService configService,
        IHotkeyService hotkeyService,
        IAutostartService autostartService,
        IBrightnessService brightnessService,
        IBrightnessSchedulerService brightnessScheduler)
    {
        _displayService = displayService;
        _hdrService = hdrService;
        _monitorService = monitorService;
        _configService = configService;
        _hotkeyService = hotkeyService;
        _autostartService = autostartService;
        _brightnessService = brightnessService;
        _brightnessScheduler = brightnessScheduler;

        _displayService.DisplayModeChanged += OnDisplayModeChanged;
        _brightnessService.BrightnessChanged += OnBrightnessChanged;
        _brightnessScheduler.BrightnessStateChanged += OnBrightnessStateChanged;

        // 从注册表读取开机自启状态
        _autoStartEnabled = _autostartService.IsAutostartEnabled();
    }

    partial void OnAutoStartEnabledChanged(bool value)
    {
        _autostartService.SetAutostart(value);
        _ = SaveAutoStartToConfigAsync(value);
    }

    private async Task SaveAutoStartToConfigAsync(bool value)
    {
        var config = await _configService.LoadAsync();
        config.AutoStart = value;
        await _configService.SaveAsync(config);
    }

    [RelayCommand]
    private async Task SetDisplayModeAsync(string modeStr)
    {
        if (!Enum.TryParse<DisplayMode>(modeStr, out var mode))
            return;

        IsLoading = true;
        StatusMessage = "正在切换...";

        try
        {
            var success = await _displayService.SetDisplayModeAsync(mode);
            StatusMessage = success
                ? $"已切换到: {GetModeDisplayName(mode)}"
                : "切换失败，请检查显示器连接";

            if (success)
            {
                CurrentMode = mode;
                // 等待 Windows 应用显示配置变更，然后重新枚举显示器
                await Task.Delay(600);
                await _monitorService.RefreshAsync();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"切换失败: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task ToggleHdrAsync(DisplayCardViewModel? card)
    {
        var display = card?.Display;
        if (display == null || !display.SupportsHdr)
            return;

        try
        {
            var success = await _hdrService.ToggleHdrAsync(display.DeviceId);
            // UI 刷新由 HdrStateChanged → MonitorEnumerationService.RefreshAsync
            // → DisplaysChanged → MainWindow.OnDisplaysChanged 事件链完成
            StatusMessage = success
                ? $"已切换 {display.DisplayName} 的 HDR"
                : "HDR 切换失败";
        }
        catch (Exception ex)
        {
            StatusMessage = $"HDR 切换失败: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task RefreshDisplaysAsync()
    {
        try
        {
            var displays = await _monitorService.GetDisplaysAsync();
            var config = await _configService.LoadAsync();
            var curveOptions = BuildCurveOptions(config);

            foreach (var old in Displays)
                old.Dispose();

            Displays = new ObservableCollection<DisplayCardViewModel>(
                displays.Select(d => new DisplayCardViewModel(
                    d,
                    curveOptions,
                    _brightnessScheduler,
                    msg => System.Windows.Application.Current?.Dispatcher.Invoke(() => StatusMessage = msg))));

            CurrentMode = _displayService.GetCurrentMode();
        }
        catch
        {
            // 容错：显示空列表
            Displays = new ObservableCollection<DisplayCardViewModel>();
        }
    }

    [RelayCommand]
    private async Task OpenBrightnessCurvesAsync()
    {
        var app = (App)System.Windows.Application.Current;
        var window = app.GetRequiredService<BrightnessCurveWindow>();
        window.Owner = System.Windows.Application.Current.MainWindow;
        await window.PrepareAsync();
        if (window.ShowDialog() == true)
        {
            await SyncCurveOptionsAndStateAsync();
            StatusMessage = "已保存并应用亮度曲线设置";
        }
    }

    [RelayCommand]
    private async Task OpenHotkeySettingsAsync()
    {
        var app = (App)System.Windows.Application.Current;
        var window = app.GetRequiredService<HotkeySettingsWindow>();
        window.Owner = System.Windows.Application.Current.MainWindow;
        await window.PrepareAsync();
        window.ShowDialog();
    }

    [RelayCommand]
    private void OpenAbout()
    {
        var app = (App)System.Windows.Application.Current;
        var vm = app.GetRequiredService<AboutViewModel>();
        var window = new AboutWindow(vm)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        window.ShowDialog();
    }

    private void OnDisplayModeChanged(object? sender, DisplayMode mode)
    {
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            CurrentMode = mode;
            StatusMessage = $"已切换到: {GetModeDisplayName(mode)}";
        });
    }

    private void OnBrightnessChanged(object? sender, (string DeviceId, int Brightness) e)
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var card = Displays.FirstOrDefault(d =>
                string.Equals(d.DeviceId, e.DeviceId, StringComparison.OrdinalIgnoreCase));
            card?.UpdateBrightnessFromBackend(e.Brightness);
        });
    }

    private void OnBrightnessStateChanged(object? sender, EventArgs e)
    {
        _ = System.Windows.Application.Current?.Dispatcher.InvokeAsync(async () =>
        {
            await SyncCurveOptionsAndStateAsync();
        });
    }

    private async Task SyncCurveOptionsAndStateAsync()
    {
        try
        {
            var config = await _configService.LoadAsync();
            var curveOptions = BuildCurveOptions(config);

            foreach (var card in Displays)
            {
                string? curveId = _brightnessScheduler.GetEffectiveCurveId(card.DeviceId);
                string? curveName = !string.IsNullOrWhiteSpace(curveId)
                    ? config.GetBrightnessCurveOrDefault(curveId).Name
                    : null;
                card.UpdateCurveStateFromBackend(curveId, curveName, curveOptions);

                var cap = _brightnessService.GetCapability(card.DeviceId);
                if (cap.IsSupported && cap.CurrentBrightness.HasValue)
                {
                    card.UpdateBrightnessFromBackend(cap.CurrentBrightness.Value);
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    private static List<CurveOptionItem> BuildCurveOptions(AppConfig config)
    {
        var list = new List<CurveOptionItem>
        {
            new() { Id = CurveOptionItem.ManualOptionId, Name = "手动（无曲线）" }
        };

        foreach (var curve in config.BrightnessCurves)
        {
            list.Add(new CurveOptionItem { Id = curve.Id, Name = curve.Name });
        }

        return list;
    }

    public static string GetModeDisplayName(DisplayMode mode) => mode switch
    {
        DisplayMode.Internal => "仅电脑屏幕",
        DisplayMode.Clone => "复制",
        DisplayMode.Extend => "扩展",
        DisplayMode.External => "仅第二屏幕",
        _ => "未知"
    };
}

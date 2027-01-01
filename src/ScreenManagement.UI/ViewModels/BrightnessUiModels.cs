using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;

namespace ScreenManagement.UI.ViewModels;

/// <summary>亮度曲线下拉框选项</summary>
public sealed class CurveOptionItem
{
    /// <summary>主窗口下拉框“手动（无曲线）”哨兵值（避免 WPF ComboBox SelectedValue 绑定 null 失配）</summary>
    public const string ManualOptionId = "";

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
}

/// <summary>
/// 下拉框选项集合的原地同步工具：尽量复用已有集合与项实例，
/// 避免重新赋值 ItemsSource 导致 ComboBox 清空 TwoWay 绑定的选中值（如 HDR 目标显示器、亮度曲线）。
/// </summary>
internal static class DisplayOptionSync
{
    public static void SyncDisplays(ObservableCollection<DisplayInfo> target, IReadOnlyList<DisplayInfo> source)
    {
        // 移除已不存在的显示器
        for (int i = target.Count - 1; i >= 0; i--)
        {
            bool exists = false;
            for (int j = 0; j < source.Count; j++)
            {
                if (string.Equals(source[j].DeviceId, target[i].DeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
                target.RemoveAt(i);
        }

        // 新显示器追加，已有显示器复用原对象并原地更新属性，保持 ComboBox 选中项引用不变
        for (int i = 0; i < source.Count; i++)
        {
            var src = source[i];
            DisplayInfo? existing = null;
            for (int j = 0; j < target.Count; j++)
            {
                if (string.Equals(target[j].DeviceId, src.DeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    existing = target[j];
                    break;
                }
            }

            if (existing == null)
            {
                target.Add(src);
            }
            else
            {
                CopyDisplayProperties(existing, src);
            }
        }
    }

    private static void CopyDisplayProperties(DisplayInfo target, DisplayInfo source)
    {
        target.DisplayName = source.DisplayName;
        target.IsPrimary = source.IsPrimary;
        target.IsInternal = source.IsInternal;
        target.IsActive = source.IsActive;
        target.SupportsHdr = source.SupportsHdr;
        target.HdrEnabled = source.HdrEnabled;
        target.SupportsBrightness = source.SupportsBrightness;
        target.IsBrightnessCapabilityCached = source.IsBrightnessCapabilityCached;
        target.BrightnessUnsupportedReason = source.BrightnessUnsupportedReason;
        target.CurrentBrightness = source.CurrentBrightness;
        target.BrightnessMethod = source.BrightnessMethod;
        target.ActiveBrightnessCurveId = source.ActiveBrightnessCurveId;
        target.ActiveBrightnessCurveName = source.ActiveBrightnessCurveName;
        target.Bounds = source.Bounds;
        target.ResolutionX = source.ResolutionX;
        target.ResolutionY = source.ResolutionY;
        target.RefreshRate = source.RefreshRate;
        target.AdapterId = source.AdapterId;
        target.SourceId = source.SourceId;
    }

    public static void SyncCurves(ObservableCollection<CurveOptionItem> target, IReadOnlyList<CurveOptionItem> source)
    {
        for (int i = target.Count - 1; i >= 0; i--)
        {
            bool exists = false;
            for (int j = 0; j < source.Count; j++)
            {
                if (string.Equals(source[j].Id, target[i].Id, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
                target.RemoveAt(i);
        }

        for (int i = 0; i < source.Count; i++)
        {
            var src = source[i];
            int existingIndex = -1;
            for (int j = 0; j < target.Count; j++)
            {
                if (string.Equals(target[j].Id, src.Id, StringComparison.OrdinalIgnoreCase))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex < 0)
            {
                target.Add(src);
            }
            else if (!string.Equals(target[existingIndex].Name, src.Name, StringComparison.Ordinal))
            {
                // CurveOptionItem 为不可变项：同名更新时替换项，调用方负责恢复选中值
                target[existingIndex] = src;
            }
        }
    }
}

/// <summary>快捷键编辑弹窗中供多选的显示器条目（不支持亮度调节的显示器禁用不可选）</summary>
public partial class SelectableDisplayItem : ObservableObject
{
    public string DeviceId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    public bool SupportsBrightness { get; init; }
    public bool IsCapabilityCached { get; init; }
    public string? UnsupportedReason { get; init; }

    [ObservableProperty] private bool _isSelected;

    public string StatusBadge
    {
        get
        {
            if (!SupportsBrightness)
                return "不支持亮度调节";
            if (!IsActive && IsCapabilityCached)
                return "未启用 · 历史支持";
            return string.Empty;
        }
    }

    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadge);

    public string TooltipText =>
        !string.IsNullOrWhiteSpace(UnsupportedReason)
            ? UnsupportedReason!
            : (SupportsBrightness ? "支持亮度调节" : "不支持亮度调节");

    partial void OnIsSelectedChanged(bool value)
    {
        if (value && !SupportsBrightness)
        {
            // 双重兜底：即使代码误设，也不允许选中不支持亮度的显示器
            IsSelected = false;
        }
    }

    public static SelectableDisplayItem FromDisplay(DisplayInfo display, bool isSelected) => new()
    {
        DeviceId = display.DeviceId,
        DisplayName = display.DisplayName,
        IsActive = display.IsActive,
        SupportsBrightness = display.SupportsBrightness,
        IsCapabilityCached = display.IsBrightnessCapabilityCached,
        UnsupportedReason = display.BrightnessUnsupportedReason,
        IsSelected = display.SupportsBrightness && isSelected
    };
}

/// <summary>主窗口单台显示器卡片 ViewModel（封装 HDR、实时亮度滑块防抖下发与曲线快捷下拉）</summary>
public partial class DisplayCardViewModel : ObservableObject, IDisposable
{
    private readonly IBrightnessSchedulerService _schedulerService;
    private readonly Action<string> _statusCallback;
    private CancellationTokenSource? _sliderDebounceCts;
    private bool _suppressCallbacks;

    [ObservableProperty] private DisplayInfo _display;
    [ObservableProperty] private int _brightness;
    [ObservableProperty] private string _selectedCurveId = CurveOptionItem.ManualOptionId;
    [ObservableProperty] private ObservableCollection<CurveOptionItem> _curveOptions = new();

    public string DeviceId => Display.DeviceId;
    public string DisplayName => Display.DisplayName;
    public bool IsPrimary => Display.IsPrimary;
    public bool IsInternal => Display.IsInternal;
    public bool IsActive => Display.IsActive;
    public bool SupportsHdr => Display.SupportsHdr;
    public bool HdrEnabled => Display.HdrEnabled;
    public int ResolutionX => Display.ResolutionX;
    public int ResolutionY => Display.ResolutionY;
    public bool SupportsBrightness => Display.SupportsBrightness;

    /// <summary>主窗口滑块与快捷曲线是否可用（必须当前激活且硬件支持）</summary>
    public bool CanControlBrightness => Display.IsActive && Display.SupportsBrightness;

    public string BrightnessValueText => CanControlBrightness ? $"{Brightness}%" : "--";

    public string BrightnessStatusText
    {
        get
        {
            if (!Display.IsActive)
                return Display.IsBrightnessCapabilityCached ? "未启用（历史支持）" : "未启用";
            if (!Display.SupportsBrightness)
                return "不支持亮度调节";

            string method = Display.BrightnessMethod switch
            {
                BrightnessControlMethod.HdrSdrWhiteLevel => "HDR SDR",
                BrightnessControlMethod.Wmi => "WMI",
                BrightnessControlMethod.DdcCi => "DDC/CI",
                _ => string.Empty
            };

            return string.IsNullOrEmpty(method) ? "亮度" : $"亮度 ({method})";
        }
    }

    public string BrightnessTooltip =>
        CanControlBrightness
            ? "拖动滑块手动调节亮度（将解除当前显示器的亮度曲线绑定）"
            : (Display.BrightnessUnsupportedReason ?? "不支持亮度调节");

    public DisplayCardViewModel(
        DisplayInfo display,
        IReadOnlyList<CurveOptionItem> curveOptions,
        IBrightnessSchedulerService schedulerService,
        Action<string> statusCallback)
    {
        _display = display;
        _schedulerService = schedulerService;
        _statusCallback = statusCallback;

        _suppressCallbacks = true;
        _curveOptions = new ObservableCollection<CurveOptionItem>(curveOptions);
        _brightness = display.CurrentBrightness ?? 50;
        _selectedCurveId = string.IsNullOrWhiteSpace(display.ActiveBrightnessCurveId)
            ? CurveOptionItem.ManualOptionId
            : display.ActiveBrightnessCurveId;
        _suppressCallbacks = false;
    }

    public void UpdateBrightnessFromBackend(int newBrightness)
    {
        _suppressCallbacks = true;
        Display.CurrentBrightness = newBrightness;
        Brightness = Math.Clamp(newBrightness, 0, 100);
        OnPropertyChanged(nameof(BrightnessValueText));
        _suppressCallbacks = false;
    }

    public void UpdateCurveStateFromBackend(string? activeCurveId, string? activeCurveName, IReadOnlyList<CurveOptionItem>? updatedOptions = null)
    {
        _suppressCallbacks = true;
        if (updatedOptions != null)
        {
            CurveOptions = new ObservableCollection<CurveOptionItem>(updatedOptions);
        }
        Display.ActiveBrightnessCurveId = activeCurveId;
        Display.ActiveBrightnessCurveName = activeCurveName;
        SelectedCurveId = string.IsNullOrWhiteSpace(activeCurveId)
            ? CurveOptionItem.ManualOptionId
            : activeCurveId;
        _suppressCallbacks = false;
    }

    partial void OnBrightnessChanged(int value)
    {
        OnPropertyChanged(nameof(BrightnessValueText));
        if (_suppressCallbacks || !CanControlBrightness)
            return;

        // 手动拖动滑块立即解除曲线绑定（UI 侧先反映，后台 180ms 防抖写入硬件）
        if (!string.IsNullOrEmpty(SelectedCurveId))
        {
            _suppressCallbacks = true;
            SelectedCurveId = CurveOptionItem.ManualOptionId;
            Display.ActiveBrightnessCurveId = null;
            Display.ActiveBrightnessCurveName = null;
            _suppressCallbacks = false;
        }

        _sliderDebounceCts?.Cancel();
        _sliderDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _sliderDebounceCts = cts;
        int target = Math.Clamp(value, 0, 100);

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(180, cts.Token);
                if (cts.Token.IsCancellationRequested)
                    return;

                bool ok = await _schedulerService.SetManualBrightnessAsync(DeviceId, target);
                if (ok)
                {
                    _statusCallback($"已手动调整 {DisplayName} 亮度至 {target}%");
                }
            }
            catch (OperationCanceledException)
            {
                // 被更新的拖动值替代
            }
            catch
            {
                // 鲁棒容错：不崩溃
            }
        });
    }

    partial void OnSelectedCurveIdChanged(string value)
    {
        if (_suppressCallbacks || !CanControlBrightness)
            return;

        string? actualCurveId = string.IsNullOrWhiteSpace(value) ? null : value;
        _ = ApplySelectedCurveAsync(actualCurveId);
    }

    private async Task ApplySelectedCurveAsync(string? curveId)
    {
        try
        {
            await _schedulerService.SetDisplayCurveAsync(DeviceId, curveId);
            if (string.IsNullOrWhiteSpace(curveId))
            {
                _statusCallback($"已停止 {DisplayName} 的亮度曲线（转为手动）");
            }
            else
            {
                var name = CurveOptions.FirstOrDefault(c => c.Id == curveId)?.Name ?? "亮度曲线";
                _statusCallback($"已为 {DisplayName} 启用亮度曲线：{name}");
            }
        }
        catch
        {
            // 鲁棒容错
        }
    }

    public void Dispose()
    {
        _sliderDebounceCts?.Cancel();
        _sliderDebounceCts?.Dispose();
        _sliderDebounceCts = null;
    }
}

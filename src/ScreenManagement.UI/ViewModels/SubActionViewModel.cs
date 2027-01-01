using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ScreenManagement.Business.Models;

namespace ScreenManagement.UI.ViewModels;

/// <summary>
/// 子动作 ViewModel（用于组合动作中的单个动作编辑：显示模式 / HDR / 亮度）
/// </summary>
public partial class SubActionViewModel : ObservableObject
{
    private readonly string _id;
    private List<string> _pendingSelectedDisplayIds = new();

    [ObservableProperty] private HotkeyActionType _actionType = HotkeyActionType.SetDisplayMode;
    [ObservableProperty] private int _targetModeIndex = 2; // 默认：扩展
    [ObservableProperty] private string? _targetDisplayId;
    [ObservableProperty] private int _hdrModeIndex; // 0=切换, 1=开启, 2=关闭
    [ObservableProperty] private ObservableCollection<DisplayInfo> _availableDisplays = new();

    // ─── 亮度子动作配置 ─────────────────────────────────────────────
    [ObservableProperty] private int _brightnessModeIndex; // 0=亮度曲线, 1=固定亮度
    [ObservableProperty] private int _targetBrightness = 60;
    [ObservableProperty] private string? _brightnessCurveId = BrightnessCurve.DefaultCurveId;
    [ObservableProperty] private bool _applyToAllDisplays = true;
    [ObservableProperty] private int _brightnessDelaySeconds = HotkeyBinding.DefaultBrightnessDelaySeconds;
    [ObservableProperty] private ObservableCollection<CurveOptionItem> _availableCurves = new();
    [ObservableProperty] private ObservableCollection<SelectableDisplayItem> _selectableDisplays = new();

    public SubActionViewModel(string? id = null)
    {
        _id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString() : id;
    }

    /// <summary>动作类型下拉索引（0=切换显示模式, 1=切换HDR, 2=设置亮度）</summary>
    public int ActionTypeIndex
    {
        get => ActionType switch
        {
            HotkeyActionType.ToggleHdr => 1,
            HotkeyActionType.SetBrightness => 2,
            _ => 0
        };
        set => ActionType = value switch
        {
            1 => HotkeyActionType.ToggleHdr,
            2 => HotkeyActionType.SetBrightness,
            _ => HotkeyActionType.SetDisplayMode
        };
    }

    public bool IsSetDisplayMode => ActionType == HotkeyActionType.SetDisplayMode;
    public bool IsToggleHdr => ActionType == HotkeyActionType.ToggleHdr;
    public bool IsSetBrightness => ActionType == HotkeyActionType.SetBrightness;
    public bool IsBrightnessCurveMode => BrightnessModeIndex == 0;
    public bool IsBrightnessFixedMode => BrightnessModeIndex == 1;
    public bool ShowSpecificDisplays => !ApplyToAllDisplays;

    partial void OnActionTypeChanged(HotkeyActionType value)
    {
        OnPropertyChanged(nameof(ActionTypeIndex));
        OnPropertyChanged(nameof(IsSetDisplayMode));
        OnPropertyChanged(nameof(IsToggleHdr));
        OnPropertyChanged(nameof(IsSetBrightness));
    }

    partial void OnBrightnessModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsBrightnessCurveMode));
        OnPropertyChanged(nameof(IsBrightnessFixedMode));
    }

    partial void OnApplyToAllDisplaysChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowSpecificDisplays));
    }

    /// <summary>刷新可选显示器与曲线列表，并尽量保留已勾选项与下拉框选中值</summary>
    public void SyncOptions(
        IReadOnlyList<DisplayInfo> displays,
        IReadOnlyList<CurveOptionItem> curves)
    {
        string? previousCurveId = BrightnessCurveId;
        string? previousTargetDisplayId = TargetDisplayId;

        // 原地同步选项集合，避免替换 ItemsSource 导致 ComboBox 双向绑定的选中值被清空
        DisplayOptionSync.SyncDisplays(AvailableDisplays, displays);
        DisplayOptionSync.SyncCurves(AvailableCurves, curves);

        if (string.IsNullOrWhiteSpace(TargetDisplayId) &&
            !string.IsNullOrWhiteSpace(previousTargetDisplayId) &&
            displays.Any(d => string.Equals(d.DeviceId, previousTargetDisplayId, StringComparison.OrdinalIgnoreCase)))
        {
            TargetDisplayId = previousTargetDisplayId;
        }

        // 优先恢复刷新前选择的曲线，否则确保当前选中的曲线 ID 在列表中有效
        if (!string.IsNullOrWhiteSpace(previousCurveId) &&
            (string.IsNullOrWhiteSpace(BrightnessCurveId) ||
             !string.Equals(BrightnessCurveId, previousCurveId, StringComparison.OrdinalIgnoreCase)) &&
            curves.Any(c => string.Equals(c.Id, previousCurveId, StringComparison.OrdinalIgnoreCase)))
        {
            BrightnessCurveId = previousCurveId;
        }
        else if (curves.Count > 0 &&
            (string.IsNullOrWhiteSpace(BrightnessCurveId) ||
             curves.All(c => !string.Equals(c.Id, BrightnessCurveId, StringComparison.OrdinalIgnoreCase))))
        {
            BrightnessCurveId = curves[0].Id;
        }

        // 将旧列表中用户的勾选变化同步到待选集合；因能力探测失败而暂时不可选的历史已选显示器
        // 保留其 ID，待刷新为支持亮度后自动恢复勾选。
        if (SelectableDisplays.Count > 0)
        {
            var selectableIds = SelectableDisplays
                .Where(d => d.SupportsBrightness)
                .Select(d => d.DeviceId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            _pendingSelectedDisplayIds.RemoveAll(id => selectableIds.Contains(id));
            foreach (var selectedId in SelectableDisplays
                         .Where(d => d.SupportsBrightness && d.IsSelected)
                         .Select(d => d.DeviceId))
            {
                if (!_pendingSelectedDisplayIds.Contains(selectedId, StringComparer.OrdinalIgnoreCase))
                    _pendingSelectedDisplayIds.Add(selectedId);
            }
        }

        var selectedSet = _pendingSelectedDisplayIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

        SelectableDisplays = new ObservableCollection<SelectableDisplayItem>(
            displays.Select(d => SelectableDisplayItem.FromDisplay(d, selectedSet.Contains(d.DeviceId))));
    }

    /// <summary>校验配置是否完整</summary>
    public bool TryValidate(out string? errorMessage)
    {
        if (IsSetBrightness && !ApplyToAllDisplays)
        {
            var selectedCount = SelectableDisplays.Count(d => d.IsSelected && d.SupportsBrightness);
            if (selectedCount == 0)
            {
                errorMessage = "亮度子动作未勾选任何支持亮度调节的目标显示器（请至少勾选一台，或勾选「全部支持亮度的显示器」）。";
                return false;
            }
        }
        errorMessage = null;
        return true;
    }

    /// <summary>从数据模型创建</summary>
    public static SubActionViewModel FromModel(HotkeyBinding model)
    {
        var vm = new SubActionViewModel(model.Id)
        {
            ActionType = model.ActionType,
            TargetModeIndex = (int)(model.TargetMode ?? DisplayMode.Extend),
            TargetDisplayId = model.TargetDisplayId,
            HdrModeIndex = model.HdrTargetState.HasValue ? (model.HdrTargetState.Value ? 1 : 2) : 0,
            BrightnessModeIndex = model.BrightnessMode == BrightnessMode.Fixed ? 1 : 0,
            TargetBrightness = Math.Clamp(model.TargetBrightness ?? 60, 0, 100),
            BrightnessCurveId = string.IsNullOrWhiteSpace(model.BrightnessCurveId)
                ? BrightnessCurve.DefaultCurveId
                : model.BrightnessCurveId,
            ApplyToAllDisplays = model.ApplyToAllDisplays,
            BrightnessDelaySeconds = model.GetBrightnessDelaySeconds()
        };

        if (model.TargetDisplayIds != null && model.TargetDisplayIds.Count > 0)
        {
            vm._pendingSelectedDisplayIds = model.TargetDisplayIds.ToList();
        }
        else if (!string.IsNullOrWhiteSpace(model.TargetDisplayId) && model.ActionType == HotkeyActionType.SetBrightness)
        {
            vm._pendingSelectedDisplayIds = new List<string> { model.TargetDisplayId };
        }

        return vm;
    }

    /// <summary>生成数据模型</summary>
    public HotkeyBinding ToModel()
    {
        List<string>? targetIds = null;
        if (IsSetBrightness && !ApplyToAllDisplays)
        {
            targetIds = SelectableDisplays
                .Where(d => d.IsSelected && d.SupportsBrightness)
                .Select(d => d.DeviceId)
                .ToList();
        }

        return new HotkeyBinding
        {
            Id = _id,
            ActionType = ActionType,
            TargetMode = IsSetDisplayMode ? (DisplayMode)TargetModeIndex : null,
            TargetDisplayId = IsToggleHdr ? TargetDisplayId : null,
            HdrTargetState = IsToggleHdr
                ? (HdrModeIndex == 1 ? (bool?)true : HdrModeIndex == 2 ? false : null)
                : null,
            BrightnessMode = IsSetBrightness
                ? (IsBrightnessFixedMode ? BrightnessMode.Fixed : BrightnessMode.Curve)
                : null,
            TargetBrightness = IsSetBrightness && IsBrightnessFixedMode
                ? Math.Clamp(TargetBrightness, 0, 100)
                : null,
            BrightnessCurveId = IsSetBrightness && IsBrightnessCurveMode
                ? (string.IsNullOrWhiteSpace(BrightnessCurveId) ? BrightnessCurve.DefaultCurveId : BrightnessCurveId)
                : null,
            ApplyToAllDisplays = IsSetBrightness && ApplyToAllDisplays,
            BrightnessDelaySeconds = IsSetBrightness
                ? Math.Clamp(BrightnessDelaySeconds,
                    HotkeyBinding.MinBrightnessDelaySeconds, HotkeyBinding.MaxBrightnessDelaySeconds)
                : null,
            TargetDisplayIds = targetIds,
            IsEnabled = true
        };
    }
}

using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;

namespace ScreenManagement.UI.ViewModels;

/// <summary>
/// 快捷键编辑弹窗 ViewModel
/// </summary>
public partial class HotkeyEditViewModel : ObservableObject
{
    private readonly IMonitorEnumerationService _monitorService;
    private readonly IConfigService _configService;
    private readonly string? _editId; // null = 新建
    private List<string> _pendingSelectedDisplayIds = new();
    private List<DisplayInfo> _cachedDisplays = new();
    private List<CurveOptionItem> _cachedCurves = new();

    [ObservableProperty] private HotkeyActionType _actionType = HotkeyActionType.SetDisplayMode;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private DisplayMode? _targetMode = DisplayMode.Extend;
    [ObservableProperty] private string? _targetDisplayId;
    [ObservableProperty] private int _hdrModeIndex; // 0=切换, 1=开启, 2=关闭
    [ObservableProperty] private bool _ctrlModifier = true;
    [ObservableProperty] private bool _altModifier;
    [ObservableProperty] private bool _shiftModifier = true;
    [ObservableProperty] private bool _winModifier;
    [ObservableProperty] private uint _keyCode = 0x71; // F2
    [ObservableProperty] private string _keyDisplay = "F2";
    [ObservableProperty] private string _conflictMessage = string.Empty;
    [ObservableProperty] private ObservableCollection<DisplayInfo> _availableDisplays = new();
    [ObservableProperty] private bool _isWaitingForKeyPress;
    [ObservableProperty] private string _title = "添加快捷键";
    [ObservableProperty] private ObservableCollection<SubActionViewModel> _subActions = new();

    // ─── 独立设置亮度动作配置 ───────────────────────────────────────
    [ObservableProperty] private int _brightnessModeIndex; // 0=亮度曲线, 1=固定亮度
    [ObservableProperty] private int _targetBrightness = 60;
    [ObservableProperty] private string? _brightnessCurveId = BrightnessCurve.DefaultCurveId;
    [ObservableProperty] private bool _applyToAllDisplays = true;
    [ObservableProperty] private ObservableCollection<CurveOptionItem> _availableCurves = new();
    [ObservableProperty] private ObservableCollection<SelectableDisplayItem> _selectableDisplays = new();

    // ─── 计算属性（用于 XAML Visibility 绑定）───────────────────────────
    public bool IsSetDisplayMode => ActionType == HotkeyActionType.SetDisplayMode;
    public bool IsToggleHdr => ActionType == HotkeyActionType.ToggleHdr;
    public bool IsSetBrightness => ActionType == HotkeyActionType.SetBrightness;
    public bool IsCompositeAction => ActionType == HotkeyActionType.CompositeAction;
    public bool IsBrightnessCurveMode => BrightnessModeIndex == 0;
    public bool IsBrightnessFixedMode => BrightnessModeIndex == 1;
    public bool ShowSpecificDisplays => !ApplyToAllDisplays;

    /// <summary>动作类型下拉索引（0=切换显示模式, 1=切换HDR, 2=设置亮度, 3=组合动作）</summary>
    public int ActionTypeIndex
    {
        get => ActionType switch
        {
            HotkeyActionType.ToggleHdr => 1,
            HotkeyActionType.SetBrightness => 2,
            HotkeyActionType.CompositeAction => 3,
            _ => 0
        };
        set => ActionType = value switch
        {
            1 => HotkeyActionType.ToggleHdr,
            2 => HotkeyActionType.SetBrightness,
            3 => HotkeyActionType.CompositeAction,
            _ => HotkeyActionType.SetDisplayMode
        };
    }

    /// <summary>目标显示模式下拉索引（0=仅电脑, 1=复制, 2=扩展, 3=仅第二屏）</summary>
    public int TargetModeIndex
    {
        get => (int)(TargetMode ?? DisplayMode.Extend);
        set => TargetMode = (DisplayMode)value;
    }

    partial void OnActionTypeChanged(HotkeyActionType value)
    {
        OnPropertyChanged(nameof(ActionTypeIndex));
        OnPropertyChanged(nameof(IsSetDisplayMode));
        OnPropertyChanged(nameof(IsToggleHdr));
        OnPropertyChanged(nameof(IsSetBrightness));
        OnPropertyChanged(nameof(IsCompositeAction));
    }

    partial void OnTargetModeChanged(DisplayMode? value)
    {
        OnPropertyChanged(nameof(TargetModeIndex));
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

    public HotkeyEditViewModel(
        IMonitorEnumerationService monitorService,
        IConfigService configService,
        HotkeyBinding? existing = null)
    {
        _monitorService = monitorService;
        _configService = configService;

        if (existing != null)
        {
            Title = "编辑快捷键";
            _editId = existing.Id;
            Name = existing.Name ?? string.Empty;
            ActionType = existing.ActionType;
            TargetMode = existing.TargetMode;
            TargetDisplayId = existing.TargetDisplayId;
            HdrModeIndex = existing.HdrTargetState.HasValue
                ? (existing.HdrTargetState.Value ? 1 : 2)
                : 0;
            KeyCode = existing.Key;
            KeyDisplay = HotkeyBindingViewModel.FormatHotkey(ModifierKeys.None, existing.Key);

            var mods = existing.Modifiers;
            CtrlModifier = mods.HasFlag(ModifierKeys.Control);
            AltModifier = mods.HasFlag(ModifierKeys.Alt);
            ShiftModifier = mods.HasFlag(ModifierKeys.Shift);
            WinModifier = mods.HasFlag(ModifierKeys.Windows);

            // 亮度配置回填
            BrightnessModeIndex = existing.BrightnessMode == BrightnessMode.Fixed ? 1 : 0;
            TargetBrightness = Math.Clamp(existing.TargetBrightness ?? 60, 0, 100);
            BrightnessCurveId = string.IsNullOrWhiteSpace(existing.BrightnessCurveId)
                ? BrightnessCurve.DefaultCurveId
                : existing.BrightnessCurveId;
            ApplyToAllDisplays = existing.ApplyToAllDisplays;
            if (existing.TargetDisplayIds != null && existing.TargetDisplayIds.Count > 0)
            {
                _pendingSelectedDisplayIds = existing.TargetDisplayIds.ToList();
            }
            else if (existing.ActionType == HotkeyActionType.SetBrightness && !string.IsNullOrWhiteSpace(existing.TargetDisplayId))
            {
                _pendingSelectedDisplayIds = new List<string> { existing.TargetDisplayId };
            }

            if (existing.SubActions != null)
            {
                foreach (var sub in existing.SubActions)
                    SubActions.Add(SubActionViewModel.FromModel(sub));
            }
        }
    }

    /// <summary>构建修饰键标志</summary>
    public ModifierKeys GetModifiers()
    {
        var mods = ModifierKeys.None;
        if (CtrlModifier) mods |= ModifierKeys.Control;
        if (AltModifier) mods |= ModifierKeys.Alt;
        if (ShiftModifier) mods |= ModifierKeys.Shift;
        if (WinModifier) mods |= ModifierKeys.Windows;
        return mods;
    }

    /// <summary>生成数据模型</summary>
    public HotkeyBinding ToModel()
    {
        List<string>? brightnessTargets = null;
        if (IsSetBrightness && !ApplyToAllDisplays)
        {
            brightnessTargets = SelectableDisplays
                .Where(d => d.IsSelected && d.SupportsBrightness)
                .Select(d => d.DeviceId)
                .ToList();
        }

        return new HotkeyBinding
        {
            Id = _editId ?? Guid.NewGuid().ToString(),
            Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(),
            ActionType = ActionType,
            TargetMode = IsSetDisplayMode ? TargetMode : null,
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
            TargetDisplayIds = brightnessTargets,
            Modifiers = GetModifiers(),
            Key = KeyCode,
            IsEnabled = true,
            SubActions = IsCompositeAction
                ? SubActions.Select(s => s.ToModel()).ToList()
                : null
        };
    }

    [RelayCommand]
    private async Task LoadDisplaysAsync()
    {
        var displays = await _monitorService.GetDisplaysAsync();
        _cachedDisplays = displays.ToList();
        AvailableDisplays = new ObservableCollection<DisplayInfo>(_cachedDisplays);

        await ReloadCurvesAsync();
        SyncSelectableDisplays();
    }

    private async Task ReloadCurvesAsync()
    {
        var config = await _configService.LoadAsync();
        config.EnsureDefaults();

        _cachedCurves = config.BrightnessCurves
            .Select(c => new CurveOptionItem { Id = c.Id, Name = c.Name })
            .ToList();
        AvailableCurves = new ObservableCollection<CurveOptionItem>(_cachedCurves);

        if (_cachedCurves.Count > 0 &&
            (string.IsNullOrWhiteSpace(BrightnessCurveId) ||
             _cachedCurves.All(c => !string.Equals(c.Id, BrightnessCurveId, StringComparison.OrdinalIgnoreCase))))
        {
            BrightnessCurveId = _cachedCurves[0].Id;
        }

        foreach (var sub in SubActions)
            sub.SyncOptions(_cachedDisplays, _cachedCurves);
    }

    private void SyncSelectableDisplays()
    {
        var selectedSet = SelectableDisplays.Count > 0
            ? SelectableDisplays.Where(d => d.IsSelected).Select(d => d.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : _pendingSelectedDisplayIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

        SelectableDisplays = new ObservableCollection<SelectableDisplayItem>(
            _cachedDisplays.Select(d => SelectableDisplayItem.FromDisplay(d, selectedSet.Contains(d.DeviceId))));

        foreach (var sub in SubActions)
            sub.SyncOptions(_cachedDisplays, _cachedCurves);
    }

    /// <summary>快捷打开亮度曲线管理窗口，保存后自动刷新可选曲线列表</summary>
    [RelayCommand]
    private async Task ManageBrightnessCurvesAsync()
    {
        var app = (App)System.Windows.Application.Current;
        var curveWindow = app.GetRequiredService<Views.BrightnessCurveWindow>();
        var owner = System.Windows.Application.Current.Windows
            .OfType<Views.HotkeyEditDialog>()
            .FirstOrDefault() ?? System.Windows.Application.Current.MainWindow;
        if (owner != null)
            curveWindow.Owner = owner;

        curveWindow.ShowDialog();
        await ReloadCurvesAsync();
    }

    [RelayCommand]
    private void StartKeyCapture()
    {
        IsWaitingForKeyPress = true;
        KeyDisplay = "按下按键...";
    }

    /// <summary>接收按键输入</summary>
    public void OnKeyPressed(uint keyCode, string keyName)
    {
        KeyCode = keyCode;
        KeyDisplay = keyName;
        IsWaitingForKeyPress = false;
    }

    [RelayCommand]
    private void AddSubAction()
    {
        var sub = new SubActionViewModel();
        sub.SyncOptions(_cachedDisplays, _cachedCurves);
        SubActions.Add(sub);
    }

    [RelayCommand]
    private void RemoveSubAction(SubActionViewModel? sub)
    {
        if (sub != null)
            SubActions.Remove(sub);
    }

    [RelayCommand]
    private void Confirm()
    {
        ConflictMessage = string.Empty;

        // 校验指定显示器亮度配置不能勾选 0 台显示器
        if (IsSetBrightness && !ApplyToAllDisplays)
        {
            if (SelectableDisplays.Count(d => d.IsSelected && d.SupportsBrightness) == 0)
            {
                ConflictMessage = "请至少勾选一台支持亮度调节的显示器，或勾选「全部支持亮度的显示器」。";
                return;
            }
        }
        else if (IsCompositeAction)
        {
            foreach (var sub in SubActions)
            {
                if (!sub.TryValidate(out var err))
                {
                    ConflictMessage = err ?? "请检查亮度子动作配置。";
                    return;
                }
            }
        }

        if (System.Windows.Application.Current.Windows
            .OfType<Views.HotkeyEditDialog>()
            .FirstOrDefault() is Views.HotkeyEditDialog dialog)
        {
            dialog.DialogResult = true;
            dialog.Close();
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (System.Windows.Application.Current.Windows
            .OfType<Views.HotkeyEditDialog>()
            .FirstOrDefault() is Views.HotkeyEditDialog dialog)
        {
            dialog.DialogResult = false;
            dialog.Close();
        }
    }
}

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
    [ObservableProperty] private int _brightnessDelaySeconds = HotkeyBinding.DefaultBrightnessDelaySeconds;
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
            BrightnessDelaySeconds = existing.GetBrightnessDelaySeconds();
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
            BrightnessDelaySeconds = IsSetBrightness
                ? Math.Clamp(BrightnessDelaySeconds,
                    HotkeyBinding.MinBrightnessDelaySeconds, HotkeyBinding.MaxBrightnessDelaySeconds)
                : null,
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
        // 先用缓存快速渲染，再主动重新探测硬件能力：切换显示模式后早先的探测可能因显示器尚未就绪
        // 而把可用显示器误判为不支持亮度，只读缓存会导致重启前都无法配置。
        await ApplyDisplaysAsync();
        try
        {
            await _monitorService.RefreshAsync();
            await ApplyDisplaysAsync();
        }
        catch
        {
            // 刷新失败时保留已加载的缓存列表
        }
    }

    private async Task ApplyDisplaysAsync()
    {
        var displays = await _monitorService.GetDisplaysAsync();
        _cachedDisplays = displays.ToList();

        // 原地同步可选显示器，避免替换 ItemsSource 导致 HDR 目标显示器下拉框的选中值被双向绑定清空
        string? previousTargetDisplayId = TargetDisplayId;
        var subTargetDisplayIds = SubActions.Select(s => (Sub: s, TargetDisplayId: s.TargetDisplayId)).ToList();

        DisplayOptionSync.SyncDisplays(AvailableDisplays, _cachedDisplays);

        if (string.IsNullOrWhiteSpace(TargetDisplayId) &&
            !string.IsNullOrWhiteSpace(previousTargetDisplayId) &&
            _cachedDisplays.Any(d => string.Equals(d.DeviceId, previousTargetDisplayId, StringComparison.OrdinalIgnoreCase)))
        {
            TargetDisplayId = previousTargetDisplayId;
        }

        foreach (var entry in subTargetDisplayIds)
        {
            if (string.IsNullOrWhiteSpace(entry.Sub.TargetDisplayId) &&
                !string.IsNullOrWhiteSpace(entry.TargetDisplayId) &&
                _cachedDisplays.Any(d => string.Equals(d.DeviceId, entry.TargetDisplayId, StringComparison.OrdinalIgnoreCase)))
            {
                entry.Sub.TargetDisplayId = entry.TargetDisplayId;
            }
        }

        await ReloadCurvesAsync();
        SyncSelectableDisplays();
    }

    private async Task ReloadCurvesAsync()
    {
        var config = await _configService.LoadAsync();
        config.EnsureDefaults();

        string? previousCurveId = BrightnessCurveId;
        _cachedCurves = config.BrightnessCurves
            .Select(c => new CurveOptionItem { Id = c.Id, Name = c.Name })
            .ToList();
        DisplayOptionSync.SyncCurves(AvailableCurves, _cachedCurves);

        // 优先恢复刷新前选择的曲线（避免替换同名曲线项时选中值被清空），否则回退到首条曲线
        if (!string.IsNullOrWhiteSpace(previousCurveId) &&
            (string.IsNullOrWhiteSpace(BrightnessCurveId) ||
             !string.Equals(BrightnessCurveId, previousCurveId, StringComparison.OrdinalIgnoreCase)) &&
            _cachedCurves.Any(c => string.Equals(c.Id, previousCurveId, StringComparison.OrdinalIgnoreCase)))
        {
            BrightnessCurveId = previousCurveId;
        }
        else if (_cachedCurves.Count > 0 &&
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

        await curveWindow.PrepareAsync();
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
        NotifySubActionMoveCommands();
    }

    [RelayCommand]
    private void RemoveSubAction(SubActionViewModel? sub)
    {
        if (sub != null)
        {
            SubActions.Remove(sub);
            NotifySubActionMoveCommands();
        }
    }

    [RelayCommand(CanExecute = nameof(CanMoveSubActionUp))]
    private void MoveSubActionUp(SubActionViewModel? sub) => MoveSubAction(sub, -1);

    [RelayCommand(CanExecute = nameof(CanMoveSubActionDown))]
    private void MoveSubActionDown(SubActionViewModel? sub) => MoveSubAction(sub, 1);

    private bool CanMoveSubActionUp(SubActionViewModel? sub) =>
        sub != null && SubActions.IndexOf(sub) > 0;

    private bool CanMoveSubActionDown(SubActionViewModel? sub)
    {
        if (sub == null)
            return false;

        int index = SubActions.IndexOf(sub);
        return index >= 0 && index < SubActions.Count - 1;
    }

    private void MoveSubAction(SubActionViewModel? sub, int offset)
    {
        if (sub == null)
            return;

        int index = SubActions.IndexOf(sub);
        int newIndex = index + offset;
        if (index < 0 || newIndex < 0 || newIndex >= SubActions.Count)
            return;

        SubActions.Move(index, newIndex);
        NotifySubActionMoveCommands();
    }

    private void NotifySubActionMoveCommands()
    {
        MoveSubActionUpCommand.NotifyCanExecuteChanged();
        MoveSubActionDownCommand.NotifyCanExecuteChanged();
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

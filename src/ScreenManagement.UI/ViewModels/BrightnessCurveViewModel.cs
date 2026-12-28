using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Services;

namespace ScreenManagement.UI.ViewModels;

/// <summary>单个亮度曲线控制点 ViewModel（支持 1 分钟 / 1% 精确编辑及画布拖拽同步）</summary>
public partial class BrightnessCurvePointViewModel : ObservableObject
{
    private bool _syncing;

    [ObservableProperty] private int _hours;
    [ObservableProperty] private int _minutes;
    [ObservableProperty] private int _brightness;

    public int MinutesOfDay => Math.Clamp(Hours, 0, 23) * 60 + Math.Clamp(Minutes, 0, 59);
    public string TimeDisplay => $"{Math.Clamp(Hours, 0, 23):D2}:{Math.Clamp(Minutes, 0, 59):D2}";

    public BrightnessCurvePointViewModel(int minutesOfDay, int brightness)
    {
        int clampedMins = Math.Clamp(minutesOfDay, 0, 1439);
        _hours = clampedMins / 60;
        _minutes = clampedMins % 60;
        _brightness = Math.Clamp(brightness, 0, 100);
    }

    partial void OnHoursChanged(int value)
    {
        if (_syncing) return;
        int clamped = Math.Clamp(value, 0, 23);
        if (clamped != value)
        {
            _syncing = true;
            Hours = clamped;
            _syncing = false;
        }
        OnPropertyChanged(nameof(MinutesOfDay));
        OnPropertyChanged(nameof(TimeDisplay));
    }

    partial void OnMinutesChanged(int value)
    {
        if (_syncing) return;
        int clamped = Math.Clamp(value, 0, 59);
        if (clamped != value)
        {
            _syncing = true;
            Minutes = clamped;
            _syncing = false;
        }
        OnPropertyChanged(nameof(MinutesOfDay));
        OnPropertyChanged(nameof(TimeDisplay));
    }

    partial void OnBrightnessChanged(int value)
    {
        if (_syncing) return;
        int clamped = Math.Clamp(value, 0, 100);
        if (clamped != value)
        {
            _syncing = true;
            Brightness = clamped;
            _syncing = false;
        }
    }

    /// <summary>由画布拖拽直接设置总分钟数和亮度</summary>
    public void SetFromCanvas(int minutesOfDay, int brightness)
    {
        int clampedMins = Math.Clamp(minutesOfDay, 0, 1439);
        int clampedBri = Math.Clamp(brightness, 0, 100);

        _syncing = true;
        Hours = clampedMins / 60;
        Minutes = clampedMins % 60;
        Brightness = clampedBri;
        _syncing = false;

        OnPropertyChanged(nameof(MinutesOfDay));
        OnPropertyChanged(nameof(TimeDisplay));
    }

    public BrightnessCurvePoint ToModel() => new()
    {
        MinutesOfDay = MinutesOfDay,
        Brightness = Math.Clamp(Brightness, 0, 100)
    };
}

/// <summary>单条亮度曲线预设 ViewModel</summary>
public partial class BrightnessCurveItemViewModel : ObservableObject
{
    [ObservableProperty] private string _id = string.Empty;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private bool _isBuiltIn;
    [ObservableProperty] private ObservableCollection<BrightnessCurvePointViewModel> _points = new();

    public bool CanDelete => !IsBuiltIn;

    public static BrightnessCurveItemViewModel FromModel(BrightnessCurve model)
    {
        var vm = new BrightnessCurveItemViewModel
        {
            Id = model.Id,
            Name = model.Name,
            IsBuiltIn = model.IsBuiltIn,
            Points = new ObservableCollection<BrightnessCurvePointViewModel>(
                model.GetNormalizedPoints().Select(p => new BrightnessCurvePointViewModel(p.MinutesOfDay, p.Brightness)))
        };
        return vm;
    }

    public BrightnessCurve ToModel() => new()
    {
        Id = Id,
        Name = string.IsNullOrWhiteSpace(Name) ? (IsBuiltIn ? BrightnessCurve.DefaultCurveName : "自定义曲线") : Name.Trim(),
        IsBuiltIn = IsBuiltIn,
        Points = Points
            .OrderBy(p => p.MinutesOfDay)
            .Select(p => p.ToModel())
            .ToList()
    };

    public void SortPoints()
    {
        var sorted = Points.OrderBy(p => p.MinutesOfDay).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int curIdx = Points.IndexOf(sorted[i]);
            if (curIdx != i && curIdx >= 0)
            {
                Points.Move(curIdx, i);
            }
        }
    }
}

/// <summary>亮度曲线管理与节律周期设置窗口 ViewModel</summary>
public partial class BrightnessCurveViewModel : ObservableObject
{
    private readonly IConfigService _configService;
    private readonly IBrightnessSchedulerService _schedulerService;
    private readonly HashSet<string> _deletedCurveIds = new(StringComparer.OrdinalIgnoreCase);
    private AppConfig? _loadedConfig;

    [ObservableProperty] private ObservableCollection<BrightnessCurveItemViewModel> _curves = new();
    [ObservableProperty] private BrightnessCurveItemViewModel? _selectedCurve;
    [ObservableProperty] private BrightnessCurvePointViewModel? _selectedPoint;
    [ObservableProperty] private int _updateIntervalMinutes = AppConfig.DefaultBrightnessUpdateIntervalMinutes;
    [ObservableProperty] private double _currentMinutes = DateTime.Now.TimeOfDay.TotalMinutes;
    [ObservableProperty] private string _statusTip = "提示：拖动节点调节 · 点击空白处新增节点 · 右键节点删除（至少保留 2 个节点）";

    /// <summary>保存并关闭窗口请求（true=保存，false=取消）</summary>
    public event Action<bool>? CloseRequested;

    public BrightnessCurveViewModel(
        IConfigService configService,
        IBrightnessSchedulerService schedulerService)
    {
        _configService = configService;
        _schedulerService = schedulerService;
    }

    partial void OnSelectedCurveChanged(BrightnessCurveItemViewModel? value)
    {
        SelectedPoint = value?.Points.FirstOrDefault();
    }

    partial void OnUpdateIntervalMinutesChanged(int value)
    {
        int clamped = Math.Clamp(
            value,
            AppConfig.MinBrightnessUpdateIntervalMinutes,
            AppConfig.MaxBrightnessUpdateIntervalMinutes);
        if (clamped != value)
        {
            UpdateIntervalMinutes = clamped;
        }
    }

    public void RefreshCurrentTime()
    {
        CurrentMinutes = DateTime.Now.TimeOfDay.TotalMinutes;
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        _deletedCurveIds.Clear();
        _loadedConfig = await _configService.LoadAsync();
        _loadedConfig.EnsureDefaults();

        UpdateIntervalMinutes = _loadedConfig.BrightnessUpdateIntervalMinutes;
        Curves = new ObservableCollection<BrightnessCurveItemViewModel>(
            _loadedConfig.BrightnessCurves.Select(BrightnessCurveItemViewModel.FromModel));
        SelectedCurve = Curves.FirstOrDefault();
        RefreshCurrentTime();
    }

    [RelayCommand]
    private void SetIntervalPreset(string minutesStr)
    {
        if (int.TryParse(minutesStr, out int mins))
        {
            UpdateIntervalMinutes = Math.Clamp(
                mins,
                AppConfig.MinBrightnessUpdateIntervalMinutes,
                AppConfig.MaxBrightnessUpdateIntervalMinutes);
        }
    }

    [RelayCommand]
    private void AddCurve()
    {
        int num = Curves.Count;
        var model = new BrightnessCurve
        {
            Id = Guid.NewGuid().ToString(),
            Name = $"自定义曲线 {num}",
            IsBuiltIn = false,
            Points = BrightnessCurve.CreateDefaultPoints()
        };
        var item = BrightnessCurveItemViewModel.FromModel(model);
        Curves.Add(item);
        SelectedCurve = item;
        StatusTip = $"已新建「{item.Name}」，可直接在画布上拖动控制点调整。";
    }

    [RelayCommand]
    private void DuplicateCurve()
    {
        if (SelectedCurve == null) return;

        var copyModel = SelectedCurve.ToModel();
        copyModel.Id = Guid.NewGuid().ToString();
        copyModel.IsBuiltIn = false;
        copyModel.Name = $"{SelectedCurve.Name} 副本";

        var item = BrightnessCurveItemViewModel.FromModel(copyModel);
        Curves.Add(item);
        SelectedCurve = item;
        StatusTip = $"已复制为「{item.Name}」。";
    }

    [RelayCommand]
    private void DeleteCurve()
    {
        if (SelectedCurve == null || SelectedCurve.IsBuiltIn)
        {
            StatusTip = "内置默认曲线不可删除，可通过「重置默认」恢复初始控制点。";
            return;
        }

        string targetId = SelectedCurve.Id;
        string targetName = SelectedCurve.Name;

        // 检查引用情况（快捷键动作 + 当前显示器运行态）
        var (hotkeyRefCount, displayRefCount) = CountCurveReferences(_loadedConfig, targetId);
        if (hotkeyRefCount > 0 || displayRefCount > 0)
        {
            var details = new List<string>();
            if (hotkeyRefCount > 0) details.Add($"{hotkeyRefCount} 个快捷键/组合动作");
            if (displayRefCount > 0) details.Add($"{displayRefCount} 处显示器运行态");

            var answer = System.Windows.MessageBox.Show(
                $"曲线「{targetName}」正在被 {string.Join(" 和 ", details)} 引用。\n\n" +
                "删除后，这些引用将自动回退为「默认节律曲线」。确定要删除吗？",
                "确认删除亮度曲线",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
                return;
        }

        _deletedCurveIds.Add(targetId);
        int idx = Curves.IndexOf(SelectedCurve);
        Curves.Remove(SelectedCurve);
        SelectedCurve = Curves.Count > 0 ? Curves[Math.Max(0, idx - 1)] : null;
        StatusTip = $"已标记删除「{targetName}」，点击「保存并应用」生效。";
    }

    [RelayCommand]
    private void ResetDefaultCurve()
    {
        if (SelectedCurve == null || !SelectedCurve.IsBuiltIn)
            return;

        SelectedCurve.Name = BrightnessCurve.DefaultCurveName;
        SelectedCurve.Points.Clear();
        foreach (var pt in BrightnessCurve.CreateDefaultPoints())
        {
            SelectedCurve.Points.Add(new BrightnessCurvePointViewModel(pt.MinutesOfDay, pt.Brightness));
        }
        SelectedPoint = SelectedCurve.Points.FirstOrDefault();
        StatusTip = "已恢复内置默认节律曲线的初始控制点，点击「保存并应用」生效。";
    }

    /// <summary>由画布点击空白处触发的新增控制点</summary>
    public void AddPointAt(int minutesOfDay, int brightness)
    {
        if (SelectedCurve == null) return;

        var pt = new BrightnessCurvePointViewModel(minutesOfDay, brightness);
        SelectedCurve.Points.Add(pt);
        SelectedCurve.SortPoints();
        SelectedPoint = pt;
        StatusTip = $"已添加节点 {pt.TimeDisplay} · {pt.Brightness}%";
    }

    /// <summary>表格下方「+ 添加节点」：自动在相邻两节点最大时间间隔中点插入平滑节点</summary>
    [RelayCommand]
    private void AddPointAuto()
    {
        if (SelectedCurve == null) return;

        var existing = SelectedCurve.Points.OrderBy(p => p.MinutesOfDay).ToList();
        int newMinute = 720; // 默认 12:00
        if (existing.Count >= 2)
        {
            int bestGap = -1;
            int bestMid = 720;
            for (int i = 0; i < existing.Count; i++)
            {
                int cur = existing[i].MinutesOfDay;
                int next = i + 1 < existing.Count
                    ? existing[i + 1].MinutesOfDay
                    : existing[0].MinutesOfDay + 1440;
                int gap = next - cur;
                if (gap > bestGap)
                {
                    bestGap = gap;
                    bestMid = (cur + gap / 2) % 1440;
                }
            }
            newMinute = bestMid;
        }
        else if (existing.Count == 1)
        {
            newMinute = (existing[0].MinutesOfDay + 720) % 1440;
        }

        int interpolatedBrightness = BrightnessCurveEvaluator.Evaluate(SelectedCurve.ToModel(), TimeSpan.FromMinutes(newMinute));
        AddPointAt(newMinute, interpolatedBrightness);
    }

    [RelayCommand]
    public void RemovePoint(BrightnessCurvePointViewModel? point)
    {
        if (SelectedCurve == null || point == null) return;

        if (SelectedCurve.Points.Count <= 2)
        {
            StatusTip = "每条亮度曲线至少需要保留 2 个控制点。";
            return;
        }

        SelectedCurve.Points.Remove(point);
        if (ReferenceEquals(SelectedPoint, point))
            SelectedPoint = SelectedCurve.Points.FirstOrDefault();
        StatusTip = $"已移除节点 {point.TimeDisplay}。";
    }

    public void SortCurrentCurvePoints()
    {
        SelectedCurve?.SortPoints();
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        // 重新读取最新配置，避免覆盖用户同时修改的其他字段
        var config = await _configService.LoadAsync();
        config.EnsureDefaults();

        config.BrightnessUpdateIntervalMinutes = Math.Clamp(
            UpdateIntervalMinutes,
            AppConfig.MinBrightnessUpdateIntervalMinutes,
            AppConfig.MaxBrightnessUpdateIntervalMinutes);

        config.BrightnessCurves = Curves
            .Select(c => c.ToModel())
            .ToList();

        // 确保被删除曲线的引用均安全回退到默认曲线
        if (_deletedCurveIds.Count > 0)
        {
            FallbackDeletedCurveReferences(config, _deletedCurveIds);
        }

        config.EnsureDefaults();
        await _configService.SaveAsync(config);

        // 通知后台调度器立即按新曲线与新周期同步运行中的显示器
        await _schedulerService.OnConfigUpdatedAsync();

        CloseRequested?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseRequested?.Invoke(false);
    }

    internal static (int HotkeyRefs, int RuntimeRefs) CountCurveReferences(AppConfig? config, string curveId)
    {
        if (config == null || string.IsNullOrWhiteSpace(curveId))
            return (0, 0);

        int hotkeyRefs = CountBindingsRecursive(config.HotkeyBindings, curveId);
        int runtimeRefs = 0;

        if (string.Equals(config.BrightnessRuntime.AllDisplaysCurveId, curveId, StringComparison.OrdinalIgnoreCase))
            runtimeRefs++;

        foreach (var assignment in config.BrightnessRuntime.DisplayAssignments.Values)
        {
            if (assignment.Mode == DisplayBrightnessAssignmentMode.Curve &&
                string.Equals(assignment.CurveId, curveId, StringComparison.OrdinalIgnoreCase))
            {
                runtimeRefs++;
            }
        }

        return (hotkeyRefs, runtimeRefs);
    }

    private static int CountBindingsRecursive(IEnumerable<HotkeyBinding>? bindings, string curveId)
    {
        if (bindings == null) return 0;
        int count = 0;
        foreach (var b in bindings)
        {
            if (b.ActionType == HotkeyActionType.SetBrightness &&
                b.BrightnessMode == BrightnessMode.Curve &&
                string.Equals(b.BrightnessCurveId, curveId, StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }

            if (b.SubActions != null && b.SubActions.Count > 0)
            {
                count += CountBindingsRecursive(b.SubActions, curveId);
            }
        }
        return count;
    }

    internal static void FallbackDeletedCurveReferences(AppConfig config, ISet<string> deletedIds)
    {
        ReplaceInBindingsRecursive(config.HotkeyBindings, deletedIds);

        if (!string.IsNullOrWhiteSpace(config.BrightnessRuntime.AllDisplaysCurveId) &&
            deletedIds.Contains(config.BrightnessRuntime.AllDisplaysCurveId))
        {
            config.BrightnessRuntime.AllDisplaysCurveId = BrightnessCurve.DefaultCurveId;
        }

        foreach (var assignment in config.BrightnessRuntime.DisplayAssignments.Values)
        {
            if (assignment.Mode == DisplayBrightnessAssignmentMode.Curve &&
                !string.IsNullOrWhiteSpace(assignment.CurveId) &&
                deletedIds.Contains(assignment.CurveId))
            {
                assignment.CurveId = BrightnessCurve.DefaultCurveId;
            }
        }
    }

    private static void ReplaceInBindingsRecursive(IEnumerable<HotkeyBinding>? bindings, ISet<string> deletedIds)
    {
        if (bindings == null) return;
        foreach (var b in bindings)
        {
            if (b.ActionType == HotkeyActionType.SetBrightness &&
                b.BrightnessMode == BrightnessMode.Curve &&
                !string.IsNullOrWhiteSpace(b.BrightnessCurveId) &&
                deletedIds.Contains(b.BrightnessCurveId))
            {
                b.BrightnessCurveId = BrightnessCurve.DefaultCurveId;
            }

            if (b.SubActions != null && b.SubActions.Count > 0)
            {
                ReplaceInBindingsRecursive(b.SubActions, deletedIds);
            }
        }
    }
}

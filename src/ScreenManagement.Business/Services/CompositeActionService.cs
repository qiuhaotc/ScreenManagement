using Microsoft.Extensions.Logging;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;

namespace ScreenManagement.Business.Services;

/// <summary>组合动作执行服务 — 支持显示模式、HDR、亮度（固定/曲线）及嵌套组合动作与状态恢复</summary>
public class CompositeActionService : ICompositeActionService
{
    /// <summary>固定亮度状态恢复的容差（±1%，兼容 WMI 离散档位与 DDC/CI 归一化四舍五入）</summary>
    public const int FixedBrightnessTolerance = 1;

    private static readonly TimeSpan SubActionDelay = TimeSpan.FromMilliseconds(500);

    private readonly IDisplayService _displayService;
    private readonly IHdrService _hdrService;
    private readonly IConfigService _configService;
    private readonly ILogger<CompositeActionService> _logger;
    private readonly IBrightnessSchedulerService? _brightnessScheduler;
    private readonly IBrightnessService? _brightnessService;
    private readonly IMonitorEnumerationService? _monitorService;
    private readonly TimeProvider _timeProvider;

    /// <summary>记录每个绑定上次切换前的显示模式，键为 binding.Id</summary>
    private readonly Dictionary<string, DisplayMode> _previousDisplayModes = new();

    /// <summary>记录每个绑定上次切换前的 HDR 状态，键为 "bindingId:displayId"</summary>
    private readonly Dictionary<string, bool> _previousHdrStates = new();

    /// <summary>记录每个亮度绑定上次切换前的状态快照，键为 binding.Id</summary>
    private readonly Dictionary<string, BrightnessRestoreSnapshot> _previousBrightnessStates = new();

    public CompositeActionService(
        IDisplayService displayService,
        IHdrService hdrService,
        IConfigService configService,
        ILogger<CompositeActionService> logger,
        IBrightnessSchedulerService? brightnessScheduler = null,
        IBrightnessService? brightnessService = null,
        IMonitorEnumerationService? monitorService = null,
        TimeProvider? timeProvider = null)
    {
        _displayService = displayService;
        _hdrService = hdrService;
        _configService = configService;
        _logger = logger;
        _brightnessScheduler = brightnessScheduler;
        _brightnessService = brightnessService;
        _monitorService = monitorService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(HotkeyBinding binding)
    {
        _logger.LogInformation("Executing action: {ActionType}", binding.ActionType);

        try
        {
            switch (binding.ActionType)
            {
                case HotkeyActionType.SetDisplayMode:
                    await ExecuteSetDisplayModeAsync(binding);
                    break;

                case HotkeyActionType.ToggleHdr:
                    await ExecuteToggleHdrAsync(binding);
                    break;

                case HotkeyActionType.SetBrightness:
                    await ExecuteSetBrightnessAsync(binding);
                    break;

                case HotkeyActionType.CompositeAction:
                    await ExecuteCompositeAsync(binding);
                    break;

                default:
                    _logger.LogWarning("Unknown action type: {ActionType}", binding.ActionType);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to execute action {ActionType}", binding.ActionType);
        }
    }

    private async Task ExecuteSetDisplayModeAsync(HotkeyBinding binding)
    {
        if (!binding.TargetMode.HasValue)
        {
            _logger.LogWarning("SetDisplayMode action has no target mode");
            return;
        }

        var config = await _configService.LoadAsync();
        if (config.EnableStateRestore)
        {
            var currentMode = _displayService.GetCurrentMode();
            if (currentMode == binding.TargetMode.Value)
            {
                // 已经处于目标状态：有历史则恢复，没有历史则不做任何操作（避免无意义的 API 调用）
                if (_previousDisplayModes.TryGetValue(binding.Id, out var prevMode))
                {
                    _previousDisplayModes.Remove(binding.Id);
                    bool restoreResult = await _displayService.SetDisplayModeAsync(prevMode);
                    _logger.LogInformation("RestoreDisplayMode({Mode}) result: {Result}", prevMode, restoreResult);
                }
                return;
            }
            // 不处于目标状态：记录当前状态，然后切换
            _previousDisplayModes[binding.Id] = currentMode;
        }

        bool result = await _displayService.SetDisplayModeAsync(binding.TargetMode.Value);
        _logger.LogInformation("SetDisplayMode({Mode}) result: {Result}", binding.TargetMode.Value, result);
    }

    private async Task ExecuteToggleHdrAsync(HotkeyBinding binding)
    {
        if (string.IsNullOrEmpty(binding.TargetDisplayId))
        {
            _logger.LogWarning("ToggleHdr action has no target display");
            return;
        }

        if (binding.HdrTargetState.HasValue)
        {
            var config = await _configService.LoadAsync();
            if (config.EnableStateRestore)
            {
                var currentHdr = await _hdrService.IsHdrEnabledAsync(binding.TargetDisplayId);
                var key = $"{binding.Id}:{binding.TargetDisplayId}";
                if (currentHdr == binding.HdrTargetState.Value)
                {
                    // 已经处于目标 HDR 状态：有历史则恢复，没有历史则不做任何操作
                    if (_previousHdrStates.TryGetValue(key, out var prevState))
                    {
                        _previousHdrStates.Remove(key);
                        bool restoreResult = await _hdrService.SetHdrAsync(binding.TargetDisplayId, prevState);
                        _logger.LogInformation("RestoreHdr({Display}, {State}) result: {Result}",
                            binding.TargetDisplayId, prevState, restoreResult);
                    }
                    return;
                }
                _previousHdrStates[key] = currentHdr;
            }

            bool result = await _hdrService.SetHdrAsync(binding.TargetDisplayId, binding.HdrTargetState.Value);
            _logger.LogInformation("SetHdr({Display}, {State}) result: {Result}",
                binding.TargetDisplayId, binding.HdrTargetState.Value, result);
        }
        else
        {
            bool result = await _hdrService.ToggleHdrAsync(binding.TargetDisplayId);
            _logger.LogInformation("ToggleHdr({Display}) result: {Result}",
                binding.TargetDisplayId, result);
        }
    }

    private async Task ExecuteSetBrightnessAsync(HotkeyBinding binding)
    {
        if (_brightnessScheduler == null)
        {
            _logger.LogWarning("SetBrightness action skipped: brightness scheduler unavailable");
            return;
        }

        var targetIds = GetBrightnessTargetIds(binding);
        if (!binding.ApplyToAllDisplays && targetIds.Count == 0)
        {
            _logger.LogWarning("SetBrightness action has no target displays");
            return;
        }

        // 先等待配置的延迟并刷新亮度能力，确保刚开启的显示器已被系统识别
        var ctx = new CompositeExecutionContext(_timeProvider.GetUtcNow());
        await PrepareBrightnessAsync(binding, ctx);

        var config = await _configService.LoadAsync();
        if (config.EnableStateRestore)
        {
            var (isAtTarget, hasControllableTargets) = await CheckBrightnessAtTargetAsync(binding, config);
            if (!hasControllableTargets && binding.BrightnessMode == BrightnessMode.Fixed)
            {
                _logger.LogInformation("SetBrightness(Fixed) skipped: no controllable active target displays");
                return;
            }

            if (isAtTarget)
            {
                if (_previousBrightnessStates.TryGetValue(binding.Id, out var prevSnapshot))
                {
                    _previousBrightnessStates.Remove(binding.Id);
                    await _brightnessScheduler.RestoreSnapshotAsync(prevSnapshot);
                    _logger.LogInformation("RestoreBrightness completed for binding {Id}", binding.Id);
                }
                return;
            }

            var snapshot = await _brightnessScheduler.CaptureSnapshotAsync(targetIds, binding.ApplyToAllDisplays);
            _previousBrightnessStates[binding.Id] = snapshot;
        }

        await ApplyBrightnessCoreAsync(binding, refreshHardwareFirst: false);
    }

    private async Task ExecuteCompositeAsync(HotkeyBinding binding)
    {
        if (binding.SubActions == null || binding.SubActions.Count == 0)
        {
            _logger.LogWarning("Composite action has no sub-actions");
            return;
        }

        var subActions = binding.SubActions;
        _logger.LogInformation("Executing {Count} sub-actions", subActions.Count);

        var config = await _configService.LoadAsync();
        var ctx = new CompositeExecutionContext(_timeProvider.GetUtcNow());

        if (!config.EnableStateRestore)
        {
            // 未启用状态恢复：直接顺序执行
            foreach (var sub in subActions)
            {
                await ApplySubActionAsync(sub, ctx);
                await Task.Delay(SubActionDelay, _timeProvider);
            }
            _logger.LogInformation("Composite action completed ({Count} sub-actions)", subActions.Count);
            return;
        }

        // 启用了状态恢复：在执行任何子动作之前，整体判断应该「应用」还是「恢复」。
        // 核心问题：子动作间有延迟且会互相影响（如切换显示模式会重置 HDR），
        // 若每个子动作各自独立检测，后面的子动作会读到被前面子动作改变后的错误状态。
        bool shouldRestore = await CheckAllSubActionsAtTargetAsync(subActions, config);

        if (shouldRestore)
        {
            _logger.LogInformation("Composite: restoring all sub-actions");
            foreach (var sub in subActions)
            {
                await RestoreSubActionAsync(sub, ctx);
                await Task.Delay(SubActionDelay, _timeProvider);
            }
        }
        else
        {
            // 先一次性采集所有子动作的当前状态（在任何切换发生之前），然后再执行切换
            _logger.LogInformation("Composite: capturing states then applying all sub-actions");
            await CaptureSubActionStatesAsync(subActions);
            foreach (var sub in subActions)
            {
                await ApplySubActionAsync(sub, ctx);
                await Task.Delay(SubActionDelay, _timeProvider);
            }
        }

        _logger.LogInformation("Composite action completed ({Count} sub-actions)", subActions.Count);
    }

    /// <summary>
    /// 检查所有子动作是否都已处于目标状态且存有历史记录（即可以全部恢复）。
    /// 在任何子动作执行之前调用，读到的是真正的"执行前"状态。
    /// </summary>
    private async Task<bool> CheckAllSubActionsAtTargetAsync(List<HotkeyBinding> subActions, AppConfig config)
    {
        foreach (var sub in subActions)
        {
            switch (sub.ActionType)
            {
                case HotkeyActionType.SetDisplayMode:
                    if (!sub.TargetMode.HasValue) return false;
                    if (_displayService.GetCurrentMode() != sub.TargetMode.Value) return false;
                    if (!_previousDisplayModes.ContainsKey(sub.Id)) return false;
                    break;

                case HotkeyActionType.ToggleHdr when sub.HdrTargetState.HasValue:
                    if (string.IsNullOrEmpty(sub.TargetDisplayId)) return false;
                    var hdrKey = $"{sub.Id}:{sub.TargetDisplayId}";
                    bool currentHdr = await _hdrService.IsHdrEnabledAsync(sub.TargetDisplayId);
                    if (currentHdr != sub.HdrTargetState.Value) return false;
                    if (!_previousHdrStates.ContainsKey(hdrKey)) return false;
                    break;

                case HotkeyActionType.SetBrightness:
                    if (_brightnessScheduler == null) continue;
                    if (!_previousBrightnessStates.ContainsKey(sub.Id)) return false;
                    var (isAtTarget, _) = await CheckBrightnessAtTargetAsync(sub, config);
                    if (!isAtTarget) return false;
                    break;

                case HotkeyActionType.CompositeAction:
                    if (!await CheckAllSubActionsAtTargetAsync(sub.SubActions ?? [], config)) return false;
                    break;

                default:
                    // 纯切换（无目标状态）或未知类型：无法判断是否处于目标，视为「需要应用」
                    return false;
            }
        }
        return true;
    }

    /// <summary>判断某亮度动作当前是否已处于目标状态（不可控显示器自动跳过且不阻断）</summary>
    private async Task<(bool IsAtTarget, bool HasControllableTargets)> CheckBrightnessAtTargetAsync(
        HotkeyBinding binding,
        AppConfig config)
    {
        if (_brightnessScheduler == null)
            return (false, false);

        var targetIds = GetBrightnessTargetIds(binding);
        if (!binding.ApplyToAllDisplays && targetIds.Count == 0)
            return (true, false);

        var controllable = await ResolveControllableDisplaysAsync(targetIds, binding.ApplyToAllDisplays);
        var mode = binding.BrightnessMode ?? BrightnessMode.Curve;

        if (mode == BrightnessMode.Curve)
        {
            string expectedCurveId = config.GetBrightnessCurveOrDefault(binding.BrightnessCurveId).Id;

            if (binding.ApplyToAllDisplays)
            {
                string? currentAllCurveId = _brightnessScheduler.GetAllDisplaysCurveId();
                bool matches = string.Equals(currentAllCurveId, expectedCurveId, StringComparison.OrdinalIgnoreCase)
                               && !_brightnessScheduler.HasNonMatchingDisplayOverrides(expectedCurveId);
                return (matches, controllable.Count > 0);
            }

            var idsToCheck = controllable.Count > 0
                ? controllable.Select(d => d.DeviceId).ToList()
                : targetIds;

            foreach (var id in idsToCheck)
            {
                string? effectiveCurve = _brightnessScheduler.GetEffectiveCurveId(id);
                if (!string.Equals(effectiveCurve, expectedCurveId, StringComparison.OrdinalIgnoreCase))
                    return (false, controllable.Count > 0);
            }
            return (true, controllable.Count > 0);
        }
        else
        {
            int expectedBrightness = Math.Clamp(binding.TargetBrightness ?? 50, 0, 100);
            if (controllable.Count == 0)
            {
                // 当前无可控制的活跃显示器：安全跳过且不阻断组合恢复
                return (true, false);
            }

            foreach (var d in controllable)
            {
                if (!string.IsNullOrWhiteSpace(_brightnessScheduler.GetEffectiveCurveId(d.DeviceId)))
                    return (false, true);

                int? currentBrightness = _brightnessService != null
                    ? (await _brightnessService.GetBrightnessAsync(d.DeviceId) ?? d.CurrentBrightness)
                    : d.CurrentBrightness;

                if (!currentBrightness.HasValue ||
                    Math.Abs(currentBrightness.Value - expectedBrightness) > FixedBrightnessTolerance)
                {
                    return (false, true);
                }
            }

            return (true, true);
        }
    }

    /// <summary>
    /// 在执行任何子动作之前，一次性将所有子动作的当前状态写入历史字典。
    /// 这样即使后续子动作改变了系统状态，每个历史值记录的都是执行前的真实状态。
    /// </summary>
    private async Task CaptureSubActionStatesAsync(List<HotkeyBinding> subActions)
    {
        foreach (var sub in subActions)
        {
            switch (sub.ActionType)
            {
                case HotkeyActionType.SetDisplayMode:
                    _previousDisplayModes[sub.Id] = _displayService.GetCurrentMode();
                    break;

                case HotkeyActionType.ToggleHdr when sub.HdrTargetState.HasValue:
                    if (!string.IsNullOrEmpty(sub.TargetDisplayId))
                    {
                        var key = $"{sub.Id}:{sub.TargetDisplayId}";
                        _previousHdrStates[key] = await _hdrService.IsHdrEnabledAsync(sub.TargetDisplayId);
                    }
                    break;

                case HotkeyActionType.SetBrightness:
                    if (_brightnessScheduler != null)
                    {
                        var targetIds = GetBrightnessTargetIds(sub);
                        if (sub.ApplyToAllDisplays || targetIds.Count > 0)
                        {
                            _previousBrightnessStates[sub.Id] = await _brightnessScheduler.CaptureSnapshotAsync(
                                targetIds, sub.ApplyToAllDisplays);
                        }
                    }
                    break;

                case HotkeyActionType.CompositeAction:
                    await CaptureSubActionStatesAsync(sub.SubActions ?? []);
                    break;
            }
        }
    }

    /// <summary>仅执行切换（状态已在 CaptureSubActionStatesAsync 中保存），不再重复检测。</summary>
    private async Task ApplySubActionAsync(HotkeyBinding sub, CompositeExecutionContext ctx)
    {
        switch (sub.ActionType)
        {
            case HotkeyActionType.SetDisplayMode:
                if (sub.TargetMode.HasValue)
                {
                    bool r = await _displayService.SetDisplayModeAsync(sub.TargetMode.Value);
                    if (r) ctx.MarkDisplayOrHdrChanged(_timeProvider.GetUtcNow());
                    _logger.LogInformation("[Composite] SetDisplayMode({Mode}) result: {Result}", sub.TargetMode.Value, r);
                }
                break;

            case HotkeyActionType.ToggleHdr when sub.HdrTargetState.HasValue:
                if (!string.IsNullOrEmpty(sub.TargetDisplayId))
                {
                    bool r = await _hdrService.SetHdrAsync(sub.TargetDisplayId, sub.HdrTargetState.Value);
                    if (r) ctx.MarkDisplayOrHdrChanged(_timeProvider.GetUtcNow());
                    _logger.LogInformation("[Composite] SetHdr({Display}, {State}) result: {Result}",
                        sub.TargetDisplayId, sub.HdrTargetState.Value, r);
                }
                break;

            case HotkeyActionType.ToggleHdr:
                if (!string.IsNullOrEmpty(sub.TargetDisplayId))
                {
                    bool r = await _hdrService.ToggleHdrAsync(sub.TargetDisplayId);
                    if (r) ctx.MarkDisplayOrHdrChanged(_timeProvider.GetUtcNow());
                    _logger.LogInformation("[Composite] ToggleHdr({Display}) result: {Result}", sub.TargetDisplayId, r);
                }
                break;

            case HotkeyActionType.SetBrightness:
                await PrepareBrightnessAsync(sub, ctx);
                await ApplyBrightnessCoreAsync(sub, refreshHardwareFirst: false);
                break;

            case HotkeyActionType.CompositeAction:
                // 嵌套组合：状态已由外层递归采集，直接应用
                foreach (var nested in sub.SubActions ?? [])
                {
                    await ApplySubActionAsync(nested, ctx);
                    await Task.Delay(SubActionDelay, _timeProvider);
                }
                break;
        }
    }

    /// <summary>仅执行恢复（从历史字典读取），不再重新检测当前状态。</summary>
    private async Task RestoreSubActionAsync(HotkeyBinding sub, CompositeExecutionContext ctx)
    {
        switch (sub.ActionType)
        {
            case HotkeyActionType.SetDisplayMode:
                if (_previousDisplayModes.TryGetValue(sub.Id, out var prevMode))
                {
                    _previousDisplayModes.Remove(sub.Id);
                    bool r = await _displayService.SetDisplayModeAsync(prevMode);
                    if (r) ctx.MarkDisplayOrHdrChanged(_timeProvider.GetUtcNow());
                    _logger.LogInformation("[Composite] RestoreDisplayMode({Mode}) result: {Result}", prevMode, r);
                }
                break;

            case HotkeyActionType.ToggleHdr when sub.HdrTargetState.HasValue:
                if (!string.IsNullOrEmpty(sub.TargetDisplayId))
                {
                    var key = $"{sub.Id}:{sub.TargetDisplayId}";
                    if (_previousHdrStates.TryGetValue(key, out var prevHdr))
                    {
                        _previousHdrStates.Remove(key);
                        bool r = await _hdrService.SetHdrAsync(sub.TargetDisplayId, prevHdr);
                        if (r) ctx.MarkDisplayOrHdrChanged(_timeProvider.GetUtcNow());
                        _logger.LogInformation("[Composite] RestoreHdr({Display}, {State}) result: {Result}",
                            sub.TargetDisplayId, prevHdr, r);
                    }
                }
                break;

            case HotkeyActionType.ToggleHdr:
                // 纯切换没有历史状态，按恢复语义再 toggle 一次
                if (!string.IsNullOrEmpty(sub.TargetDisplayId))
                {
                    bool r = await _hdrService.ToggleHdrAsync(sub.TargetDisplayId);
                    if (r) ctx.MarkDisplayOrHdrChanged(_timeProvider.GetUtcNow());
                    _logger.LogInformation("[Composite] ToggleHdr(restore) {Display} result: {Result}", sub.TargetDisplayId, r);
                }
                break;

            case HotkeyActionType.SetBrightness:
                if (_brightnessScheduler != null &&
                    _previousBrightnessStates.TryGetValue(sub.Id, out var prevSnapshot))
                {
                    _previousBrightnessStates.Remove(sub.Id);
                    await PrepareBrightnessAsync(sub, ctx);
                    await _brightnessScheduler.RestoreSnapshotAsync(prevSnapshot, refreshHardwareFirst: false);
                    _logger.LogInformation("[Composite] RestoreBrightness completed for {Id}", sub.Id);
                }
                break;

            case HotkeyActionType.CompositeAction:
                foreach (var nested in sub.SubActions ?? [])
                {
                    await RestoreSubActionAsync(nested, ctx);
                    await Task.Delay(SubActionDelay, _timeProvider);
                }
                break;
        }
    }

    private async Task ApplyBrightnessCoreAsync(HotkeyBinding binding, bool refreshHardwareFirst)
    {
        if (_brightnessScheduler == null)
            return;

        var targetIds = GetBrightnessTargetIds(binding);
        if (!binding.ApplyToAllDisplays && targetIds.Count == 0)
            return;

        var mode = binding.BrightnessMode ?? BrightnessMode.Curve;
        if (mode == BrightnessMode.Fixed)
        {
            int brightness = Math.Clamp(binding.TargetBrightness ?? 50, 0, 100);
            await _brightnessScheduler.ApplyFixedBrightnessAsync(
                targetIds, binding.ApplyToAllDisplays, brightness, refreshHardwareFirst);
        }
        else
        {
            string curveId = string.IsNullOrWhiteSpace(binding.BrightnessCurveId)
                ? BrightnessCurve.DefaultCurveId
                : binding.BrightnessCurveId;
            await _brightnessScheduler.ApplyCurveAsync(
                targetIds, binding.ApplyToAllDisplays, curveId, refreshHardwareFirst);
        }
    }

    /// <summary>
    /// 亮度执行前准备：等待配置的延迟（默认 5 秒，1–10 秒），再重新探测显示器与亮度通道，
    /// 避免显示模式切换后显示器尚未开启/就绪导致亮度无法下发或误判为不支持。
    /// 组合动作中多个亮度子动作共用同一参考时间（最近一次显示模式/HDR 切换或动作开始），不会重复累计等待。
    /// </summary>
    private async Task PrepareBrightnessAsync(HotkeyBinding binding, CompositeExecutionContext ctx)
    {
        int delaySeconds = binding.GetBrightnessDelaySeconds();
        var targetTime = ctx.ReferenceAt + TimeSpan.FromSeconds(delaySeconds);
        var remaining = targetTime - _timeProvider.GetUtcNow();

        bool waited = false;
        if (remaining > TimeSpan.Zero)
        {
            _logger.LogDebug(
                "Waiting {Remaining} before setting brightness for binding {BindingId} (configured {Seconds}s)",
                remaining, binding.Id, delaySeconds);
            await Task.Delay(remaining, _timeProvider);
            waited = true;
        }

        bool displayChanged = ctx.ConsumeDisplayOrHdrChanged();
        bool needsRefresh = displayChanged ||
                            waited ||
                            ctx.LastBrightnessRefreshAt == null ||
                            ctx.LastBrightnessRefreshAt.Value < ctx.ReferenceAt;
        if (!needsRefresh)
            return;

        if (_monitorService != null)
        {
            await _monitorService.RefreshAsync();
        }
        else if (_brightnessService != null)
        {
            await _brightnessService.RefreshCapabilitiesAsync();
        }

        ctx.LastBrightnessRefreshAt = _timeProvider.GetUtcNow();
    }

    private async Task<List<DisplayInfo>> ResolveControllableDisplaysAsync(
        List<string> targetIds,
        bool applyToAll)
    {
        var result = new List<DisplayInfo>();
        if (_monitorService == null)
            return result;

        var displays = await _monitorService.GetDisplaysAsync();
        var targetSet = !applyToAll
            ? new HashSet<string>(targetIds, StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var d in displays)
        {
            if (!d.IsActive)
                continue;

            if (targetSet != null && !targetSet.Contains(d.DeviceId))
                continue;

            bool supported = _brightnessService != null
                ? _brightnessService.GetCapability(d.DeviceId).IsSupported
                : d.SupportsBrightness;

            if (supported)
                result.Add(d);
        }

        return result;
    }

    private static List<string> GetBrightnessTargetIds(HotkeyBinding binding)
    {
        if (binding.TargetDisplayIds != null && binding.TargetDisplayIds.Count > 0)
        {
            return binding.TargetDisplayIds
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(binding.TargetDisplayId))
            return new List<string> { binding.TargetDisplayId };

        return new List<string>();
    }

    private sealed class CompositeExecutionContext
    {
        private bool _displayOrHdrChanged;

        public CompositeExecutionContext(DateTimeOffset startedAt)
        {
            ReferenceAt = startedAt;
        }

        /// <summary>亮度延迟的参考时间：最近一次显示模式/HDR 切换时间，初始为动作开始时间</summary>
        public DateTimeOffset ReferenceAt { get; private set; }

        /// <summary>最近一次亮度能力重新探测时间</summary>
        public DateTimeOffset? LastBrightnessRefreshAt { get; set; }

        public void MarkDisplayOrHdrChanged(DateTimeOffset timestamp)
        {
            _displayOrHdrChanged = true;
            ReferenceAt = timestamp;
        }

        public bool ConsumeDisplayOrHdrChanged()
        {
            bool changed = _displayOrHdrChanged;
            _displayOrHdrChanged = false;
            return changed;
        }
    }
}

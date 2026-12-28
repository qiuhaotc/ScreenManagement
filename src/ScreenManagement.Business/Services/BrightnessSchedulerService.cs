using Microsoft.Extensions.Logging;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;

namespace ScreenManagement.Business.Services;

/// <summary>
/// 24 小时亮度曲线后台节律调度服务实现。
/// 采用整点时钟对齐触发（如 15 分钟对齐 :00/:15/:30/:45），常规周期内仅在目标亮度变化时写入显示器。
/// </summary>
public sealed class BrightnessSchedulerService : IBrightnessSchedulerService
{
    private readonly IBrightnessService _brightnessService;
    private readonly IMonitorEnumerationService _monitorService;
    private readonly IConfigService _configService;
    private readonly IDisplayService _displayService;
    private readonly IHdrService _hdrService;
    private readonly ILogger<BrightnessSchedulerService> _logger;
    private readonly TimeProvider _timeProvider;

    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly Dictionary<string, int> _lastAppliedCurveBrightness = new(StringComparer.OrdinalIgnoreCase);

    private BrightnessRuntimeConfig _runtime = new();
    private List<BrightnessCurve> _curves = new() { BrightnessCurve.CreateDefault() };
    private int _intervalMinutes = AppConfig.DefaultBrightnessUpdateIntervalMinutes;

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private CancellationTokenSource? _envDebounceCts;
    private readonly object _debounceLock = new();
    private bool _disposed;

    public event EventHandler? BrightnessStateChanged;

    public BrightnessSchedulerService(
        IBrightnessService brightnessService,
        IMonitorEnumerationService monitorService,
        IConfigService configService,
        IDisplayService displayService,
        IHdrService hdrService,
        ILogger<BrightnessSchedulerService> logger,
        TimeProvider? timeProvider = null)
    {
        _brightnessService = brightnessService;
        _monitorService = monitorService;
        _configService = configService;
        _displayService = displayService;
        _hdrService = hdrService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _displayService.DisplayModeChanged += OnDisplayModeChanged;
        _hdrService.HdrStateChanged += OnHdrStateChanged;
    }

    /// <summary>
    /// 计算当前本地时间到下一个整点对齐刻度的等待时长。
    /// 例：interval=15，10:07:20 → 10:15:00（7m40s）；23:50:00 → 次日 00:00:00（10m）。
    /// </summary>
    internal static TimeSpan ComputeDelayToNextAlignedTick(DateTime localNow, int intervalMinutes)
    {
        int clampedInterval = Math.Clamp(
            intervalMinutes,
            AppConfig.MinBrightnessUpdateIntervalMinutes,
            AppConfig.MaxBrightnessUpdateIntervalMinutes);

        int currentTotalMinutes = localNow.Hour * 60 + localNow.Minute;
        int nextAlignedMinutes = ((currentTotalMinutes / clampedInterval) + 1) * clampedInterval;

        DateTime nextTick = nextAlignedMinutes >= 1440
            ? localNow.Date.AddDays(1)
            : localNow.Date.AddMinutes(nextAlignedMinutes);

        TimeSpan delay = nextTick - localNow;
        return delay < TimeSpan.FromMilliseconds(200)
            ? TimeSpan.FromMilliseconds(200)
            : delay;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
            return;

        await ReloadFromConfigLockedAsync();

        // 确保硬件能力与显示器列表已初始化，再立即同步持久化运行态中的曲线（避免启动期重复探测）
        try
        {
            await _monitorService.GetDisplaysAsync();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Initial monitor load in BrightnessSchedulerService failed");
        }

        await SyncCurvesNowAsync(forceRefreshHardware: false, forceApply: true);
        RestartSchedulerLoop();
    }

    /// <inheritdoc />
    public void Stop()
    {
        var cts = Interlocked.Exchange(ref _loopCts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { /* ignore */ }
            cts.Dispose();
        }
    }

    /// <inheritdoc />
    public async Task ApplyFixedBrightnessAsync(
        IReadOnlyList<string>? targetDisplayIds,
        bool applyToAll,
        int brightness,
        bool refreshHardwareFirst = false)
    {
        int clamped = Math.Clamp(brightness, 0, 100);

        if (refreshHardwareFirst)
        {
            await _brightnessService.RefreshCapabilitiesAsync();
        }

        var displays = await _monitorService.GetDisplaysAsync();
        var targets = ResolveControllableTargets(displays, targetDisplayIds, applyToAll);

        await _stateLock.WaitAsync();
        try
        {
            if (applyToAll)
            {
                _runtime.AllDisplaysCurveId = null;
                _runtime.DisplayAssignments.Clear();
                _lastAppliedCurveBrightness.Clear();
            }
            else if (targetDisplayIds != null)
            {
                foreach (var id in targetDisplayIds.Where(x => !string.IsNullOrWhiteSpace(x)))
                {
                    SetDisplayManualUnsafe(id);
                }
            }

            await PersistRuntimeUnsafeAsync();
        }
        finally
        {
            _stateLock.Release();
        }

        foreach (var display in targets)
        {
            bool ok = await _brightnessService.SetBrightnessAsync(display.DeviceId, clamped);
            _logger.LogInformation(
                "ApplyFixedBrightness({Display}, {Brightness}%) result: {Result}",
                display.DisplayName, clamped, ok);
        }

        RaiseStateChangedSafe();
    }

    /// <inheritdoc />
    public async Task ApplyCurveAsync(
        IReadOnlyList<string>? targetDisplayIds,
        bool applyToAll,
        string curveId,
        bool refreshHardwareFirst = false)
    {
        if (refreshHardwareFirst)
        {
            await _brightnessService.RefreshCapabilitiesAsync();
        }

        string resolvedCurveId;
        await _stateLock.WaitAsync();
        try
        {
            resolvedCurveId = ResolveExistingCurveIdUnsafe(curveId);

            if (applyToAll)
            {
                _runtime.AllDisplaysCurveId = resolvedCurveId;
                _runtime.DisplayAssignments.Clear();
                _lastAppliedCurveBrightness.Clear();
            }
            else if (targetDisplayIds != null)
            {
                foreach (var id in targetDisplayIds.Where(x => !string.IsNullOrWhiteSpace(x)))
                {
                    _runtime.DisplayAssignments[id] = new DisplayBrightnessAssignment
                    {
                        Mode = DisplayBrightnessAssignmentMode.Curve,
                        CurveId = resolvedCurveId
                    };
                    _lastAppliedCurveBrightness.Remove(id);
                }
            }

            await PersistRuntimeUnsafeAsync();
        }
        finally
        {
            _stateLock.Release();
        }

        // 仅对相关显示器立即应用一次当前时刻亮度（forceApply: true）
        await ApplyCurvesForTargetsAsync(
            applyToAll ? null : targetDisplayIds,
            forceApply: true);

        RaiseStateChangedSafe();
    }

    /// <inheritdoc />
    public async Task<bool> SetManualBrightnessAsync(string deviceId, int brightness)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;

        int clamped = Math.Clamp(brightness, 0, 100);
        bool runtimeChanged = false;

        await _stateLock.WaitAsync();
        try
        {
            string? beforeCurve = _runtime.GetEffectiveCurveId(deviceId);
            SetDisplayManualUnsafe(deviceId);
            string? afterCurve = _runtime.GetEffectiveCurveId(deviceId);
            runtimeChanged = !string.Equals(beforeCurve, afterCurve, StringComparison.OrdinalIgnoreCase);

            if (runtimeChanged)
            {
                await PersistRuntimeUnsafeAsync();
            }
        }
        finally
        {
            _stateLock.Release();
        }

        bool ok = await _brightnessService.SetBrightnessAsync(deviceId, clamped);
        if (runtimeChanged || ok)
        {
            RaiseStateChangedSafe();
        }
        return ok;
    }

    /// <inheritdoc />
    public async Task SetDisplayCurveAsync(string deviceId, string? curveId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return;

        if (string.IsNullOrWhiteSpace(curveId))
        {
            await _stateLock.WaitAsync();
            try
            {
                SetDisplayManualUnsafe(deviceId);
                await PersistRuntimeUnsafeAsync();
            }
            finally
            {
                _stateLock.Release();
            }

            RaiseStateChangedSafe();
            return;
        }

        await ApplyCurveAsync(new[] { deviceId }, applyToAll: false, curveId: curveId);
    }

    /// <inheritdoc />
    public string? GetEffectiveCurveId(string deviceId)
    {
        _stateLock.Wait();
        try
        {
            return _runtime.GetEffectiveCurveId(deviceId);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <inheritdoc />
    public string? GetAllDisplaysCurveId()
    {
        _stateLock.Wait();
        try
        {
            return _runtime.AllDisplaysCurveId;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <inheritdoc />
    public bool HasNonMatchingDisplayOverrides(string expectedAllDisplaysCurveId)
    {
        _stateLock.Wait();
        try
        {
            foreach (var assignment in _runtime.DisplayAssignments.Values)
            {
                if (assignment.Mode != DisplayBrightnessAssignmentMode.Curve ||
                    !string.Equals(assignment.CurveId, expectedAllDisplaysCurveId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<BrightnessRestoreSnapshot> CaptureSnapshotAsync(
        IReadOnlyList<string>? targetDisplayIds,
        bool applyToAll)
    {
        var displays = await _monitorService.GetDisplaysAsync();
        var activeControllable = ResolveControllableTargets(displays, targetDisplayIds, applyToAll);

        BrightnessRuntimeConfig runtimeClone;
        await _stateLock.WaitAsync();
        try
        {
            runtimeClone = _runtime.Clone();
        }
        finally
        {
            _stateLock.Release();
        }

        var entries = new List<DisplayBrightnessRestoreEntry>();
        var capturedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in activeControllable)
        {
            capturedIds.Add(d.DeviceId);
            int? curBrightness = await _brightnessService.GetBrightnessAsync(d.DeviceId) ?? d.CurrentBrightness;
            runtimeClone.DisplayAssignments.TryGetValue(d.DeviceId, out var explicitAssignment);
            entries.Add(new DisplayBrightnessRestoreEntry
            {
                DeviceId = d.DeviceId,
                PreviousCurveId = runtimeClone.GetEffectiveCurveId(d.DeviceId),
                PreviousBrightness = curBrightness,
                PreviousExplicitAssignment = explicitAssignment?.Clone()
            });
        }

        // 若是指定显示器列表且其中部分当前未激活，也记录它们之前的曲线绑定以便恢复配置
        if (!applyToAll && targetDisplayIds != null)
        {
            foreach (var id in targetDisplayIds.Where(x => !string.IsNullOrWhiteSpace(x) && !capturedIds.Contains(x)))
            {
                runtimeClone.DisplayAssignments.TryGetValue(id, out var explicitAssignment);
                entries.Add(new DisplayBrightnessRestoreEntry
                {
                    DeviceId = id,
                    PreviousCurveId = runtimeClone.GetEffectiveCurveId(id),
                    PreviousBrightness = null,
                    PreviousExplicitAssignment = explicitAssignment?.Clone()
                });
            }
        }

        return new BrightnessRestoreSnapshot
        {
            WasApplyToAll = applyToAll,
            PreviousAllDisplaysCurveId = runtimeClone.AllDisplaysCurveId,
            PreviousAssignments = runtimeClone.DisplayAssignments,
            TargetDisplayEntries = entries
        };
    }

    /// <inheritdoc />
    public async Task RestoreSnapshotAsync(BrightnessRestoreSnapshot snapshot, bool refreshHardwareFirst = false)
    {
        if (snapshot == null)
            return;

        if (refreshHardwareFirst)
        {
            await _brightnessService.RefreshCapabilitiesAsync();
        }

        await _stateLock.WaitAsync();
        try
        {
            if (snapshot.WasApplyToAll)
            {
                _runtime.AllDisplaysCurveId = snapshot.PreviousAllDisplaysCurveId;
                _runtime.DisplayAssignments = new Dictionary<string, DisplayBrightnessAssignment>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var kv in snapshot.PreviousAssignments)
                {
                    _runtime.DisplayAssignments[kv.Key] = kv.Value.Clone();
                }
                _lastAppliedCurveBrightness.Clear();
            }
            else
            {
                foreach (var entry in snapshot.TargetDisplayEntries)
                {
                    if (entry.PreviousExplicitAssignment != null)
                    {
                        _runtime.DisplayAssignments[entry.DeviceId] = entry.PreviousExplicitAssignment.Clone();
                    }
                    else
                    {
                        _runtime.DisplayAssignments.Remove(entry.DeviceId);
                    }
                    _lastAppliedCurveBrightness.Remove(entry.DeviceId);
                }
            }

            await PersistRuntimeUnsafeAsync();
        }
        finally
        {
            _stateLock.Release();
        }

        // 先对恢复为曲线的显示器立即下发当前时刻亮度
        var curveDisplayIds = snapshot.TargetDisplayEntries
            .Where(e => !string.IsNullOrWhiteSpace(e.PreviousCurveId))
            .Select(e => e.DeviceId)
            .ToList();

        if (snapshot.WasApplyToAll && !string.IsNullOrWhiteSpace(snapshot.PreviousAllDisplaysCurveId))
        {
            await ApplyCurvesForTargetsAsync(null, forceApply: true);
        }
        else if (curveDisplayIds.Count > 0)
        {
            await ApplyCurvesForTargetsAsync(curveDisplayIds, forceApply: true);
        }

        // 再对恢复为固定/手动亮度的显示器下发切换前亮度值（不支持/未激活直接安全跳过）
        foreach (var entry in snapshot.TargetDisplayEntries)
        {
            if (string.IsNullOrWhiteSpace(entry.PreviousCurveId) && entry.PreviousBrightness.HasValue)
            {
                await _brightnessService.SetBrightnessAsync(entry.DeviceId, entry.PreviousBrightness.Value);
            }
        }

        RaiseStateChangedSafe();
    }

    /// <inheritdoc />
    public async Task OnConfigUpdatedAsync()
    {
        if (_disposed)
            return;

        await ReloadFromConfigLockedAsync();

        await _stateLock.WaitAsync();
        try
        {
            _lastAppliedCurveBrightness.Clear();
        }
        finally
        {
            _stateLock.Release();
        }

        await SyncCurvesNowAsync(forceRefreshHardware: false, forceApply: true);
        RestartSchedulerLoop();
        RaiseStateChangedSafe();
    }

    /// <inheritdoc />
    public async Task SyncCurvesNowAsync(bool forceRefreshHardware = false, bool forceApply = true)
    {
        if (_disposed)
            return;

        try
        {
            if (forceRefreshHardware)
            {
                await _brightnessService.RefreshCapabilitiesAsync();
            }

            await ApplyCurvesForTargetsAsync(filterDeviceIds: null, forceApply: forceApply);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SyncCurvesNowAsync failed, safely ignored");
        }
    }

    /// <inheritdoc />
    public void NotifySystemPowerResume()
    {
        if (_disposed)
            return;

        ScheduleDebouncedEnvironmentResync(delayMs: 1500, refreshMonitors: true);
    }

    /// <inheritdoc />
    public void NotifyDisplayEnvironmentChanged()
    {
        if (_disposed)
            return;

        ScheduleDebouncedEnvironmentResync(delayMs: 800, refreshMonitors: true);
    }

    private void OnDisplayModeChanged(object? sender, DisplayMode mode)
    {
        NotifyDisplayEnvironmentChanged();
    }

    private void OnHdrStateChanged(object? sender, EventArgs e)
    {
        // HDR 状态变化需要在 DDC/CI 与 HDR SDR 白电平通道间自动切换并重同步运行中的曲线
        ScheduleDebouncedEnvironmentResync(delayMs: 600, refreshMonitors: false);
    }

    private void ScheduleDebouncedEnvironmentResync(int delayMs, bool refreshMonitors)
    {
        CancellationTokenSource cts;
        lock (_debounceLock)
        {
            if (_disposed) return;
            _envDebounceCts?.Cancel();
            _envDebounceCts?.Dispose();
            cts = new CancellationTokenSource();
            _envDebounceCts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, cts.Token);
                if (cts.Token.IsCancellationRequested || _disposed)
                    return;

                if (refreshMonitors)
                {
                    await _monitorService.RefreshAsync();
                }
                else
                {
                    await _brightnessService.RefreshCapabilitiesAsync(cts.Token);
                }

                await SyncCurvesNowAsync(forceRefreshHardware: false, forceApply: true);
                RaiseStateChangedSafe();
            }
            catch (OperationCanceledException)
            {
                // 被后续防抖请求替代
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Debounced brightness resync failed, safely ignored");
            }
        });
    }

    private void RestartSchedulerLoop()
    {
        Stop();
        if (_disposed)
            return;

        var cts = new CancellationTokenSource();
        _loopCts = cts;
        _loopTask = Task.Run(() => RunAlignedLoopAsync(cts.Token));
    }

    private async Task RunAlignedLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && !_disposed)
        {
            try
            {
                int interval;
                await _stateLock.WaitAsync(token);
                try
                {
                    interval = _intervalMinutes;
                }
                finally
                {
                    _stateLock.Release();
                }

                DateTime now = _timeProvider.GetLocalNow().DateTime;
                TimeSpan delay = ComputeDelayToNextAlignedTick(now, interval);

                _logger.LogDebug(
                    "Next brightness curve evaluation scheduled in {Delay} (interval={Interval}m)",
                    delay, interval);

                await Task.Delay(delay, _timeProvider, token);

                if (token.IsCancellationRequested || _disposed)
                    break;

                // 常规周期触发：仅在目标亮度相对上次下发值发生变化时才写入硬件
                await SyncCurvesNowAsync(forceRefreshHardware: false, forceApply: false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Brightness scheduler loop iteration failed, retrying next cycle");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), _timeProvider, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task ApplyCurvesForTargetsAsync(IReadOnlyList<string>? filterDeviceIds, bool forceApply)
    {
        var displays = await _monitorService.GetDisplaysAsync();
        if (displays.Count == 0)
            return;

        HashSet<string>? filterSet = filterDeviceIds != null
            ? new HashSet<string>(filterDeviceIds, StringComparer.OrdinalIgnoreCase)
            : null;

        var workItems = new List<(string DeviceId, string DisplayName, int TargetBrightness)>();
        TimeSpan currentTime = _timeProvider.GetLocalNow().TimeOfDay;

        await _stateLock.WaitAsync();
        try
        {
            foreach (var display in displays)
            {
                if (!display.IsActive)
                    continue;

                if (filterSet != null && !filterSet.Contains(display.DeviceId))
                    continue;

                string? curveId = _runtime.GetEffectiveCurveId(display.DeviceId);
                if (string.IsNullOrWhiteSpace(curveId))
                    continue;

                // 确认实时硬件能力确实支持亮度调节，不支持直接跳过
                var cap = _brightnessService.GetCapability(display.DeviceId);
                if (!cap.IsSupported)
                    continue;

                var curve = FindCurveUnsafe(curveId);
                int target = BrightnessCurveEvaluator.Evaluate(curve, currentTime);

                if (!forceApply &&
                    _lastAppliedCurveBrightness.TryGetValue(display.DeviceId, out int lastVal) &&
                    lastVal == target)
                {
                    continue;
                }

                workItems.Add((display.DeviceId, display.DisplayName, target));
            }
        }
        finally
        {
            _stateLock.Release();
        }

        if (workItems.Count == 0)
            return;

        bool anyApplied = false;
        foreach (var (deviceId, displayName, target) in workItems)
        {
            bool ok = await _brightnessService.SetBrightnessAsync(deviceId, target);
            if (ok)
            {
                anyApplied = true;
                await _stateLock.WaitAsync();
                try
                {
                    _lastAppliedCurveBrightness[deviceId] = target;
                }
                finally
                {
                    _stateLock.Release();
                }

                _logger.LogInformation(
                    "Brightness curve applied {Target}% to {Display}",
                    target, displayName);
            }
            else
            {
                _logger.LogDebug("Skipped brightness curve write for {Display} (device unavailable or failed)", displayName);
            }
        }

        if (anyApplied)
        {
            RaiseStateChangedSafe();
        }
    }

    private List<DisplayInfo> ResolveControllableTargets(
        IReadOnlyList<DisplayInfo> displays,
        IReadOnlyList<string>? targetDisplayIds,
        bool applyToAll)
    {
        var result = new List<DisplayInfo>();
        HashSet<string>? targetSet = !applyToAll && targetDisplayIds != null
            ? new HashSet<string>(targetDisplayIds, StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var d in displays)
        {
            if (!d.IsActive)
                continue;

            if (targetSet != null && !targetSet.Contains(d.DeviceId))
                continue;

            if (_brightnessService.GetCapability(d.DeviceId).IsSupported)
            {
                result.Add(d);
            }
        }

        return result;
    }

    private async Task ReloadFromConfigLockedAsync()
    {
        var config = await _configService.LoadAsync();
        config.EnsureDefaults();

        await _stateLock.WaitAsync();
        try
        {
            _curves = config.BrightnessCurves.Select(c => c.Clone()).ToList();
            _intervalMinutes = config.BrightnessUpdateIntervalMinutes;
            _runtime = config.BrightnessRuntime.Clone();

            // 确保运行态中引用的曲线都仍存在，已删除的回退到默认曲线
            if (!string.IsNullOrWhiteSpace(_runtime.AllDisplaysCurveId))
            {
                _runtime.AllDisplaysCurveId = ResolveExistingCurveIdUnsafe(_runtime.AllDisplaysCurveId);
            }

            foreach (var assignment in _runtime.DisplayAssignments.Values)
            {
                if (assignment.Mode == DisplayBrightnessAssignmentMode.Curve)
                {
                    assignment.CurveId = ResolveExistingCurveIdUnsafe(assignment.CurveId);
                }
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private void SetDisplayManualUnsafe(string deviceId)
    {
        _lastAppliedCurveBrightness.Remove(deviceId);

        if (!string.IsNullOrWhiteSpace(_runtime.AllDisplaysCurveId))
        {
            // 全局动态曲线开启时，需要保留显式 Manual 条目以使该屏脱离全屏曲线
            _runtime.DisplayAssignments[deviceId] = new DisplayBrightnessAssignment
            {
                Mode = DisplayBrightnessAssignmentMode.Manual,
                CurveId = null
            };
        }
        else
        {
            // 无全局曲线时直接移除单屏绑定，保持配置整洁
            _runtime.DisplayAssignments.Remove(deviceId);
        }
    }

    private string ResolveExistingCurveIdUnsafe(string? curveId)
    {
        if (!string.IsNullOrWhiteSpace(curveId) &&
            _curves.Any(c => string.Equals(c.Id, curveId, StringComparison.OrdinalIgnoreCase)))
        {
            return curveId;
        }
        return BrightnessCurve.DefaultCurveId;
    }

    private BrightnessCurve FindCurveUnsafe(string? curveId)
    {
        if (!string.IsNullOrWhiteSpace(curveId))
        {
            var found = _curves.FirstOrDefault(c =>
                string.Equals(c.Id, curveId, StringComparison.OrdinalIgnoreCase));
            if (found != null)
                return found;
        }

        return _curves.FirstOrDefault(c =>
            string.Equals(c.Id, BrightnessCurve.DefaultCurveId, StringComparison.OrdinalIgnoreCase))
            ?? BrightnessCurve.CreateDefault();
    }

    private async Task PersistRuntimeUnsafeAsync()
    {
        try
        {
            var config = await _configService.LoadAsync();
            config.BrightnessRuntime = _runtime.Clone();
            await _configService.SaveAsync(config);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist brightness runtime state");
        }
    }

    private void RaiseStateChangedSafe()
    {
        try
        {
            BrightnessStateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "BrightnessStateChanged subscriber threw");
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _displayService.DisplayModeChanged -= OnDisplayModeChanged;
        _hdrService.HdrStateChanged -= OnHdrStateChanged;

        Stop();

        lock (_debounceLock)
        {
            _envDebounceCts?.Cancel();
            _envDebounceCts?.Dispose();
            _envDebounceCts = null;
        }

        _stateLock.Dispose();
    }
}

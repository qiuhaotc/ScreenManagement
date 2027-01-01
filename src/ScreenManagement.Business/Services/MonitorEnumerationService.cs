using Microsoft.Extensions.Logging;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Native;
using System.Runtime.InteropServices;

namespace ScreenManagement.Business.Services;

/// <summary>显示器枚举服务 — 使用 CCD QueryDisplayConfig 枚举显示器并聚合 HDR 与亮度能力</summary>
public class MonitorEnumerationService : IMonitorEnumerationService
{
    private readonly ILogger<MonitorEnumerationService> _logger;
    private readonly IHdrService _hdrService;
    private readonly IBrightnessService? _brightnessService;
    private readonly IConfigService? _configService;
    private static readonly TimeSpan[] CapabilityRetryDelays =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(3),
        TimeSpan.FromSeconds(5)
    ];

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly object _capabilityRetryLock = new();
    private readonly HashSet<string> _knownSupportedDisplayIds = new(StringComparer.OrdinalIgnoreCase);
    private List<DisplayInfo> _cachedDisplays = new();
    private HashSet<string> _pendingCapabilityRetryIds = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _capabilityRetryCts;

    public MonitorEnumerationService(
        ILogger<MonitorEnumerationService> logger,
        IHdrService hdrService,
        IBrightnessService? brightnessService = null,
        IConfigService? configService = null)
    {
        _logger = logger;
        _hdrService = hdrService;
        _brightnessService = brightnessService;
        _configService = configService;

        // HDR 状态变更时自动刷新缓存
        _hdrService.HdrStateChanged += async (s, e) => await RefreshAsync();

        // 亮度变更时同步更新内存缓存中的 CurrentBrightness
        if (_brightnessService != null)
        {
            _brightnessService.BrightnessChanged += (_, args) =>
            {
                var target = _cachedDisplays.FirstOrDefault(d =>
                    string.Equals(d.DeviceId, args.DeviceId, StringComparison.OrdinalIgnoreCase));
                if (target != null)
                {
                    target.CurrentBrightness = args.Brightness;
                }
            };
        }

        // 配置变更时同步更新内存缓存中的曲线绑定信息（不触发硬件重探测）
        if (_configService != null)
        {
            _configService.ConfigChanged += (_, config) =>
            {
                foreach (var display in _cachedDisplays)
                {
                    UpdateCurveInfoOnDisplay(display, config);
                }
            };
        }
    }

    /// <inheritdoc />
    public event EventHandler<IReadOnlyList<DisplayInfo>>? DisplaysChanged;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DisplayInfo>> GetDisplaysAsync()
    {
        if (_cachedDisplays.Count > 0)
            return _cachedDisplays.AsReadOnly();

        await RefreshInternalAsync(skipIfPopulated: true);
        return _cachedDisplays.AsReadOnly();
    }

    /// <inheritdoc />
    public Task RefreshAsync() => RefreshInternalAsync(skipIfPopulated: false);

    private async Task RefreshInternalAsync(bool skipIfPopulated, bool allowCapabilityRetry = true)
    {
        await _refreshLock.WaitAsync();
        try
        {
            if (skipIfPopulated && _cachedDisplays.Count > 0)
                return;

            if (_brightnessService != null)
            {
                await _brightnessService.RefreshCapabilitiesAsync();
            }

            AppConfig? config = null;
            if (_configService != null)
            {
                try
                {
                    config = await _configService.LoadAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to load config during monitor refresh");
                }
            }

            var (displays, cacheChanged) = await Task.Run(() => EnumerateActiveDisplays(config));

            if (cacheChanged && config != null && _configService != null)
            {
                try
                {
                    await _configService.SaveAsync(config);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to persist brightness capability cache");
                }
            }

            var previousDisplays = _cachedDisplays;
            _cachedDisplays = displays;
            if (allowCapabilityRetry)
            {
                ScheduleCapabilityRetriesIfNeeded(previousDisplays, displays, config);
            }
            DisplaysChanged?.Invoke(this, displays.AsReadOnly());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "RefreshAsync failed");
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>使用 CCD API 枚举所有显示路径并附加 HDR / 亮度信息</summary>
    private (List<DisplayInfo> Displays, bool CacheChanged) EnumerateActiveDisplays(AppConfig? config)
    {
        var displays = new List<DisplayInfo>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool cacheChanged = false;

        // 第一步：查询活动路径，获取完整的分辨率、刷新率等信息
        cacheChanged |= EnumerateDisplayPaths(NativeTypes.QDC_ONLY_ACTIVE_PATHS, displays, seenTargets, markAsActive: true, config);

        // 第二步：查询所有路径，将已连接但当前未激活的显示器也加入列表
        cacheChanged |= EnumerateDisplayPaths(NativeTypes.QDC_ALL_PATHS, displays, seenTargets, markAsActive: false, config);

        _logger.LogInformation("Enumerated {Total} display(s) ({Active} active, {Inactive} inactive)",
            displays.Count,
            displays.Count(d => d.IsActive),
            displays.Count(d => !d.IsActive));

        return (displays, cacheChanged);
    }

    /// <summary>按指定标志枚举显示路径，将结果追加到 displays 列表中</summary>
    private bool EnumerateDisplayPaths(
        uint flags,
        List<DisplayInfo> displays,
        HashSet<string> seenTargets,
        bool markAsActive,
        AppConfig? config)
    {
        bool cacheChanged = false;
        int error = NativeMethods.GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount);
        if (error != NativeTypes.ERROR_SUCCESS)
        {
            _logger.LogWarning("GetDisplayConfigBufferSizes(flags={Flags}) failed: {Error}", flags, error);
            return false;
        }

        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        error = NativeMethods.QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        if (error != NativeTypes.ERROR_SUCCESS)
        {
            _logger.LogWarning("QueryDisplayConfig(flags={Flags}) failed: {Error}", flags, error);
            return false;
        }

        // 仅在枚举活动路径时才判断"第一个"作为主显示器
        bool firstActive = markAsActive;

        for (int i = 0; i < pathCount; i++)
        {
            var path = paths[i];

            // 先获取设备名称，以便使用稳定的 monitorDevicePath 作为唯一标识
            var (friendlyName, outputTechnology, monitorDevicePath, success) =
                GetTargetDeviceName(path.targetInfo.adapterId, path.targetInfo.id);

            // 优先使用 monitorDevicePath（跨重启稳定），回退到 adapterId:targetId（LUID，重启后会变）
            string deviceId = !string.IsNullOrEmpty(monitorDevicePath)
                ? monitorDevicePath
                : $"{path.targetInfo.adapterId}:{path.targetInfo.id}";

            if (!seenTargets.Add(deviceId))
                continue;

            bool isInternal =
                outputTechnology == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL ||
                outputTechnology == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED ||
                outputTechnology == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED_WIN ||
                outputTechnology == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED ||
                outputTechnology == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED_WIN;

            // 在"所有路径"查询中，判断是否为真实物理连接的显示器：
            // 必须满足 GetTargetDeviceName 成功，且拥有 EDID 友好名称（证明有真实显示器），
            // 或者是内置显示器（嵌入式面板通常无 EDID 名称）。
            if (!markAsActive && (!success || (string.IsNullOrWhiteSpace(friendlyName) && !isInternal)))
                continue;

            var display = new DisplayInfo
            {
                DeviceId = deviceId,
                DisplayName = !string.IsNullOrWhiteSpace(friendlyName)
                    ? friendlyName
                    : (isInternal ? "内置显示器" : $"显示器 {displays.Count + 1}"),
                IsInternal = isInternal,
                IsActive = markAsActive,
                IsPrimary = markAsActive && firstActive,
                AdapterId = (uint)(path.targetInfo.adapterId & 0xFFFFFFFF),
                SourceId = path.sourceInfo.id
            };

            if (markAsActive)
            {
                firstActive = false;

                // 分辨率：从 source 模式信息读取
                uint srcIdx = path.sourceInfo.modeInfoIdx;
                if (srcIdx != NativeTypes.DISPLAYCONFIG_PATH_MODE_IDX_INVALID && srcIdx < modeCount)
                {
                    var srcMode = modes[srcIdx].info.sourceMode;
                    display.ResolutionX = (int)srcMode.width;
                    display.ResolutionY = (int)srcMode.height;
                }

                // 刷新率
                if (path.targetInfo.refreshRate.Denominator > 0)
                {
                    display.RefreshRate = path.targetInfo.refreshRate.Numerator
                                        / path.targetInfo.refreshRate.Denominator;
                }
            }

            // HDR 支持与状态（连接但未激活的显示器也可查询）
            try
            {
                display.SupportsHdr = _hdrService.SupportsHdr(deviceId);
                if (display.SupportsHdr)
                {
                    display.HdrEnabled = _hdrService.IsHdrEnabledAsync(deviceId)
                        .GetAwaiter().GetResult();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to query HDR info for {Display}", display.DisplayName);
            }

            // 亮度能力与运行态曲线信息
            cacheChanged |= PopulateBrightnessInfo(display, config);

            displays.Add(display);
        }

        return cacheChanged;
    }

    private bool PopulateBrightnessInfo(DisplayInfo display, AppConfig? config)
    {
        bool cacheChanged = false;

        if (_brightnessService != null)
        {
            if (display.IsActive)
            {
                var cap = _brightnessService.GetCapability(display.DeviceId);
                display.SupportsBrightness = cap.IsSupported;
                display.IsBrightnessCapabilityCached = false;
                display.BrightnessMethod = cap.Method;
                display.CurrentBrightness = cap.CurrentBrightness;
                display.BrightnessUnsupportedReason = cap.IsSupported
                    ? null
                    : (cap.UnsupportedReason ?? BrightnessService.DefaultUnsupportedReason);

                // 更新持久化历史能力缓存：仅记录/保留“支持亮度”的探测结果。
                // 显示模式切换后 DDC/CI 可能短暂探测失败，不能用 false 覆盖历史 true，
                // 否则未激活时无法预配置，且只能重启程序重新探测才能恢复。
                if (cap.IsSupported)
                {
                    _knownSupportedDisplayIds.Add(display.DeviceId);
                }

                if (config != null && cap.IsSupported)
                {
                    if (!config.BrightnessCapabilityCache.TryGetValue(display.DeviceId, out bool prev) || !prev)
                    {
                        config.BrightnessCapabilityCache[display.DeviceId] = true;
                        cacheChanged = true;
                    }
                }
            }
            else
            {
                // 未启用显示器：按历史能力缓存判定是否允许预配置
                bool cachedSupported = config != null &&
                    config.BrightnessCapabilityCache.TryGetValue(display.DeviceId, out bool cached) &&
                    cached;

                display.SupportsBrightness = cachedSupported;
                display.IsBrightnessCapabilityCached = cachedSupported;
                display.BrightnessMethod = BrightnessControlMethod.None;
                display.CurrentBrightness = null;
                display.BrightnessUnsupportedReason = cachedSupported
                    ? "显示器当前未启用（基于上次连接记录支持亮度调节）"
                    : "显示器当前未启用且未检测到亮度调节支持";
            }
        }

        if (config != null)
        {
            UpdateCurveInfoOnDisplay(display, config);
        }

        return cacheChanged;
    }

    /// <summary>
    /// 在显示模式/拓扑变化后，若存在刚变为激活或历史上支持亮度、但本次探测未拿到亮度通道的显示器，
    /// 安排延迟重试探测，等待显示器完全开启/DDC/CI 就绪后自动恢复亮度能力。
    /// </summary>
    private void ScheduleCapabilityRetriesIfNeeded(
        List<DisplayInfo> previousDisplays,
        List<DisplayInfo> displays,
        AppConfig? config)
    {
        // 保留上一轮尚未完成的重试目标，避免显示模式切换引发的多次相邻刷新互相取消重试。
        HashSet<string> candidates;
        lock (_capabilityRetryLock)
        {
            candidates = new HashSet<string>(_pendingCapabilityRetryIds, StringComparer.OrdinalIgnoreCase);
        }

        candidates.RemoveWhere(id => !displays.Any(d =>
            d.IsActive && !d.SupportsBrightness &&
            string.Equals(d.DeviceId, id, StringComparison.OrdinalIgnoreCase)));

        foreach (var display in displays)
        {
            if (!display.IsActive || display.SupportsBrightness)
                continue;

            bool historicallySupported =
                _knownSupportedDisplayIds.Contains(display.DeviceId) ||
                (config != null &&
                 config.BrightnessCapabilityCache.TryGetValue(display.DeviceId, out bool known) && known);

            // 上一次枚举中未激活/不存在、本次变为激活：典型为切换显示模式后显示器刚开启，
            // 早期探测可能因显示器尚未就绪而失败，需要延迟重试。
            bool newlyActive = previousDisplays.Count > 0 && !previousDisplays.Any(p =>
                string.Equals(p.DeviceId, display.DeviceId, StringComparison.OrdinalIgnoreCase) && p.IsActive);

            if (historicallySupported || newlyActive)
                candidates.Add(display.DeviceId);
        }

        if (candidates.Count == 0)
        {
            CancellationTokenSource? old = null;
            lock (_capabilityRetryLock)
            {
                _pendingCapabilityRetryIds.Clear();
                old = _capabilityRetryCts;
                _capabilityRetryCts = null;
            }
            old?.Cancel();
            return;
        }

        var cts = new CancellationTokenSource();
        CancellationTokenSource? previousCts;
        lock (_capabilityRetryLock)
        {
            _pendingCapabilityRetryIds = candidates;
            previousCts = _capabilityRetryCts;
            _capabilityRetryCts = cts;
        }
        previousCts?.Cancel();

        _logger.LogDebug("Scheduling delayed brightness capability retry for {Count} display(s)", candidates.Count);
        _ = Task.Run(() => RunCapabilityRetryLoopAsync(candidates, cts));
    }

    private async Task RunCapabilityRetryLoopAsync(HashSet<string> deviceIds, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            foreach (var delay in CapabilityRetryDelays)
            {
                await Task.Delay(delay, token);
                if (token.IsCancellationRequested)
                    return;

                await RefreshInternalAsync(skipIfPopulated: false, allowCapabilityRetry: false);

                bool anyPending = _cachedDisplays.Any(d =>
                    d.IsActive && !d.SupportsBrightness && deviceIds.Contains(d.DeviceId));
                if (!anyPending)
                {
                    _logger.LogInformation("Brightness capability re-probed successfully after display environment change");
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 被后续刷新替代
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Delayed brightness capability retry failed");
        }
        finally
        {
            lock (_capabilityRetryLock)
            {
                if (ReferenceEquals(_capabilityRetryCts, cts))
                {
                    _capabilityRetryCts = null;
                    _pendingCapabilityRetryIds.Clear();
                }
            }
        }
    }

    private static void UpdateCurveInfoOnDisplay(DisplayInfo display, AppConfig config)
    {
        string? curveId = config.BrightnessRuntime.GetEffectiveCurveId(display.DeviceId);
        if (!string.IsNullOrWhiteSpace(curveId))
        {
            var curve = config.GetBrightnessCurveOrDefault(curveId);
            display.ActiveBrightnessCurveId = curve.Id;
            display.ActiveBrightnessCurveName = curve.Name;
        }
        else
        {
            display.ActiveBrightnessCurveId = null;
            display.ActiveBrightnessCurveName = null;
        }
    }

    /// <summary>获取目标显示器的友好名称、输出技术和稳定设备路径</summary>
    private (string friendlyName, uint outputTechnology, string monitorDevicePath, bool success) GetTargetDeviceName(
        long adapterId, uint targetId)
    {
        try
        {
            var request = new DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = NativeTypes.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                    adapterId = adapterId,
                    id = targetId
                }
            };

            int error = NativeMethods.DisplayConfigGetDeviceInfo(ref request);
            if (error != NativeTypes.ERROR_SUCCESS)
            {
                _logger.LogDebug("DisplayConfigGetDeviceInfo (target name) failed: {Error}", error);
                return (string.Empty, 0, string.Empty, false);
            }

            return (request.monitorFriendlyDeviceName, request.outputTechnology, request.monitorDevicePath, true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GetTargetDeviceName failed for target {TargetId}", targetId);
            return (string.Empty, 0, string.Empty, false);
        }
    }
}

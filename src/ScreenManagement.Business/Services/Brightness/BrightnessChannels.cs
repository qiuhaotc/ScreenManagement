using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Native;

namespace ScreenManagement.Business.Services.Brightness;

/// <summary>单台显示器的底层亮度控制通道抽象（便于测试与资源管理）</summary>
internal interface IBrightnessChannel : IDisposable
{
    string DeviceId { get; }
    BrightnessControlMethod Method { get; }
    int? LastKnownBrightness { get; }
    bool TryGetBrightness(out int brightness);
    bool TrySetBrightness(int brightness);
}

/// <summary>亮度底层硬件通道探测提供器抽象（用于隔离 Win32/WMI 以便单元测试）</summary>
internal interface IBrightnessBackendProvider
{
    Task<IReadOnlyDictionary<string, IBrightnessChannel>> ProbeActiveChannelsAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>设备标识与数值换算辅助工具（提取为静态方法便于单测）</summary>
internal static class BrightnessHelper
{
    public const double MinSdrWhiteLevelNits = 80.0;
    public const double MaxSdrWhiteLevelNits = 480.0;

    /// <summary>
    /// 从 CCD monitorDevicePath 提取 DeviceInstanceId。
    /// 例：\\?\DISPLAY#DELA1D2#5&amp;1234&amp;0&amp;UID4356#{e6f07b5f-...} → DISPLAY\DELA1D2\5&amp;1234&amp;0&amp;UID4356
    /// </summary>
    public static string? ExtractDeviceInstanceId(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
            return null;

        int index = devicePath.IndexOf("DISPLAY", StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return null;

        var fields = devicePath.Substring(index).Split('#');
        if (fields.Length < 3)
            return null;

        return string.Join(@"\", fields[0], fields[1], fields[2]);
    }

    /// <summary>在 WMI 支持的离散亮度档位中找到最接近目标亮度的档位</summary>
    public static byte FindNearestLevel(byte[] levels, int targetBrightness)
    {
        int clamped = Math.Clamp(targetBrightness, 0, 100);
        if (levels == null || levels.Length == 0)
            return (byte)clamped;

        byte best = levels[0];
        int minDiff = Math.Abs(best - clamped);
        for (int i = 1; i < levels.Length; i++)
        {
            int diff = Math.Abs(levels[i] - clamped);
            if (diff < minDiff)
            {
                minDiff = diff;
                best = levels[i];
            }
        }
        return best;
    }

    /// <summary>将 SDR 白电平原始值（80 nits 倍数 × 1000）换算为 0–100%</summary>
    public static int SdrWhiteLevelRawToPercent(uint rawSdrWhiteLevel)
    {
        double nits = rawSdrWhiteLevel / 1000.0 * MinSdrWhiteLevelNits;
        double pct = (nits - MinSdrWhiteLevelNits) / (MaxSdrWhiteLevelNits - MinSdrWhiteLevelNits) * 100.0;
        return Math.Clamp((int)Math.Round(pct, MidpointRounding.AwayFromZero), 0, 100);
    }

    /// <summary>将 0–100% 亮度换算为 SDR 白电平原始值（80 nits 倍数 × 1000）</summary>
    public static uint PercentToSdrWhiteLevelRaw(int brightnessPercent)
    {
        int clamped = Math.Clamp(brightnessPercent, 0, 100);
        double nits = MinSdrWhiteLevelNits + clamped / 100.0 * (MaxSdrWhiteLevelNits - MinSdrWhiteLevelNits);
        return (uint)Math.Round(nits / MinSdrWhiteLevelNits * 1000.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>将硬件原始区间 [min, max] 归一化为 0–100%</summary>
    public static int NormalizeRawBrightness(uint min, uint current, uint max)
    {
        if (max <= min)
            return Math.Clamp((int)current, 0, 100);

        uint clampedCurrent = Math.Clamp(current, min, max);
        double pct = (double)(clampedCurrent - min) / (max - min) * 100.0;
        return Math.Clamp((int)Math.Round(pct, MidpointRounding.AwayFromZero), 0, 100);
    }

    /// <summary>将 0–100% 亮度反算为硬件原始值 [min, max]</summary>
    public static uint DenormalizeToRawBrightness(int brightnessPercent, uint min, uint max)
    {
        int clamped = Math.Clamp(brightnessPercent, 0, 100);
        if (max <= min)
            return (uint)clamped;

        double raw = min + clamped / 100.0 * (max - min);
        return (uint)Math.Clamp((long)Math.Round(raw, MidpointRounding.AwayFromZero), min, max);
    }

    /// <summary>
    /// 解析 DDC/CI Capabilities ASCII 字符串中的 VCP 功能码列表（参考 Monitorian）。
    /// 示例："(prot(monitor)type(lcd)vcp(02 04 10 12 14(01 05 08) 60(0F 11)))" → { 0x02, 0x04, 0x10, 0x12, 0x14, 0x60 }
    /// </summary>
    public static HashSet<byte> ParseVcpCodes(string? capabilitiesString)
    {
        var result = new HashSet<byte>();
        if (string.IsNullOrWhiteSpace(capabilitiesString))
            return result;

        int index = capabilitiesString.IndexOf("vcp", StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return result;

        int depth = 0;
        var hexBuf = new StringBuilder(2);

        for (int i = index + 3; i < capabilitiesString.Length; i++)
        {
            char c = capabilitiesString[i];
            if (c > 0x7F)
                break;

            if (c == '(')
            {
                if (depth == 1 && hexBuf.Length > 0)
                {
                    if (byte.TryParse(hexBuf.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte code))
                        result.Add(code);
                    hexBuf.Clear();
                }
                depth++;
                continue;
            }

            if (c == ')')
            {
                if (depth == 1 && hexBuf.Length > 0)
                {
                    if (byte.TryParse(hexBuf.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte code))
                        result.Add(code);
                    hexBuf.Clear();
                }
                depth--;
                if (depth < 1)
                    break;
                continue;
            }

            if (depth == 1)
            {
                if (IsHexChar(c))
                {
                    hexBuf.Append(c);
                    if (hexBuf.Length == 2)
                    {
                        if (byte.TryParse(hexBuf.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte code))
                            result.Add(code);
                        hexBuf.Clear();
                    }
                }
                else if (hexBuf.Length > 0)
                {
                    if (byte.TryParse(hexBuf.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte code))
                        result.Add(code);
                    hexBuf.Clear();
                }
            }
        }

        return result;
    }

    private static bool IsHexChar(char c) =>
        c is (>= '0' and <= '9') or (>= 'A' and <= 'F') or (>= 'a' and <= 'f');
}

/// <summary>通道 1：HDR 模式下通过 CCD SDR 白电平控制亮度</summary>
internal sealed class HdrSdrBrightnessChannel : IBrightnessChannel
{
    private readonly long _adapterId;
    private readonly uint _targetId;
    private readonly IBrightnessChannel? _fallbackChannel;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private bool _disposed;

    public string DeviceId { get; }
    public BrightnessControlMethod Method => BrightnessControlMethod.HdrSdrWhiteLevel;
    public int? LastKnownBrightness { get; private set; }

    public HdrSdrBrightnessChannel(
        string deviceId,
        long adapterId,
        uint targetId,
        int initialBrightness,
        IBrightnessChannel? fallbackChannel,
        ILogger logger)
    {
        DeviceId = deviceId;
        _adapterId = adapterId;
        _targetId = targetId;
        LastKnownBrightness = initialBrightness;
        _fallbackChannel = fallbackChannel;
        _logger = logger;
    }

    public bool TryGetBrightness(out int brightness)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                brightness = 0;
                return false;
            }

            if (TryReadSdrWhiteLevel(_adapterId, _targetId, out int pct))
            {
                LastKnownBrightness = pct;
                brightness = pct;
                return true;
            }

            if (_fallbackChannel != null && _fallbackChannel.TryGetBrightness(out int fbPct))
            {
                LastKnownBrightness = fbPct;
                brightness = fbPct;
                return true;
            }

            brightness = LastKnownBrightness ?? 0;
            return LastKnownBrightness.HasValue;
        }
    }

    public bool TrySetBrightness(int brightness)
    {
        lock (_lock)
        {
            if (_disposed)
                return false;

            int clamped = Math.Clamp(brightness, 0, 100);
            try
            {
                var req = new DISPLAYCONFIG_SET_SDR_WHITE_LEVEL
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = NativeTypes.DISPLAYCONFIG_DEVICE_INFO_SET_SDR_WHITE_LEVEL,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SET_SDR_WHITE_LEVEL>(),
                        adapterId = _adapterId,
                        id = _targetId
                    },
                    SDRWhiteLevel = BrightnessHelper.PercentToSdrWhiteLevelRaw(clamped),
                    flag = 1
                };

                int error = NativeMethods.DisplayConfigSetDeviceInfo(ref req);
                if (error == NativeTypes.ERROR_SUCCESS)
                {
                    LastKnownBrightness = clamped;
                    return true;
                }

                _logger.LogDebug("SetSdrWhiteLevel failed for {DeviceId} with error {Error}", DeviceId, error);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "SetSdrWhiteLevel threw for {DeviceId}", DeviceId);
            }

            if (_fallbackChannel != null && _fallbackChannel.TrySetBrightness(clamped))
            {
                LastKnownBrightness = clamped;
                return true;
            }

            return false;
        }
    }

    public static bool TryReadSdrWhiteLevel(long adapterId, uint targetId, out int brightnessPercent)
    {
        brightnessPercent = 0;
        try
        {
            var req = new DISPLAYCONFIG_SDR_WHITE_LEVEL
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = NativeTypes.DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SDR_WHITE_LEVEL>(),
                    adapterId = adapterId,
                    id = targetId
                }
            };

            if (NativeMethods.DisplayConfigGetDeviceInfo(ref req) != NativeTypes.ERROR_SUCCESS)
                return false;

            if (req.SDRWhiteLevel == 0)
                return false;

            brightnessPercent = BrightnessHelper.SdrWhiteLevelRawToPercent(req.SDRWhiteLevel);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _fallbackChannel?.Dispose();
        }
    }
}

/// <summary>通道 2：WMI (root\wmi::WmiMonitorBrightness / WmiMonitorBrightnessMethods)</summary>
internal sealed class WmiBrightnessChannel : IBrightnessChannel
{
    private readonly string _deviceInstanceId;
    private readonly byte[] _levels;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private bool _disposed;

    public string DeviceId { get; }
    public BrightnessControlMethod Method => BrightnessControlMethod.Wmi;
    public int? LastKnownBrightness { get; private set; }

    public WmiBrightnessChannel(
        string deviceId,
        string deviceInstanceId,
        byte[] levels,
        int initialBrightness,
        ILogger logger)
    {
        DeviceId = deviceId;
        _deviceInstanceId = deviceInstanceId;
        _levels = levels;
        LastKnownBrightness = Math.Clamp(initialBrightness, 0, 100);
        _logger = logger;
    }

    public bool TryGetBrightness(out int brightness)
    {
        lock (_lock)
        {
            brightness = 0;
            if (_disposed)
                return false;

            try
            {
                using var searcher = new ManagementObjectSearcher(
                    new ManagementScope(@"root\wmi"),
                    new SelectQuery("WmiMonitorBrightness"));
                using var instances = searcher.Get();

                foreach (ManagementObject instance in instances)
                {
                    using (instance)
                    {
                        var instanceName = instance.GetPropertyValue("InstanceName") as string;
                        if (instanceName != null &&
                            instanceName.StartsWith(_deviceInstanceId, StringComparison.OrdinalIgnoreCase))
                        {
                            var val = Convert.ToInt32(instance.GetPropertyValue("CurrentBrightness"));
                            brightness = Math.Clamp(val, 0, 100);
                            LastKnownBrightness = brightness;
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "WMI GetBrightness failed for {DeviceId}", DeviceId);
            }

            return false;
        }
    }

    public bool TrySetBrightness(int brightness)
    {
        lock (_lock)
        {
            if (_disposed)
                return false;

            byte targetLevel = BrightnessHelper.FindNearestLevel(_levels, brightness);

            try
            {
                using var searcher = new ManagementObjectSearcher(
                    new ManagementScope(@"root\wmi"),
                    new SelectQuery("WmiMonitorBrightnessMethods"));
                using var instances = searcher.Get();

                foreach (ManagementObject instance in instances)
                {
                    using (instance)
                    {
                        var instanceName = instance.GetPropertyValue("InstanceName") as string;
                        if (instanceName != null &&
                            instanceName.StartsWith(_deviceInstanceId, StringComparison.OrdinalIgnoreCase))
                        {
                            object? result = instance.InvokeMethod(
                                "WmiSetBrightness",
                                new object[] { (uint)int.MaxValue, targetLevel });

                            bool success = result is null || (result is uint code && code == 0);
                            if (success)
                            {
                                LastKnownBrightness = targetLevel;
                                return true;
                            }

                            _logger.LogDebug("WmiSetBrightness returned error {Result} for {DeviceId}", result, DeviceId);
                            return false;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "WMI SetBrightness failed for {DeviceId}", DeviceId);
            }

            return false;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
        }
    }
}

/// <summary>通道 3：DDC/CI（dxva2.dll 高阶接口 + 低阶 VCP 0x10 回退 + 瞬时错误重试）</summary>
internal sealed class DdcCiBrightnessChannel : IBrightnessChannel
{
    public const byte VcpCodeLuminance = 0x10;

    private readonly SafePhysicalMonitorHandle _handle;
    private readonly bool _supportsHighLevel;
    private readonly bool _supportsLowLevel;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private uint _minBrightness;
    private uint _maxBrightness;
    private bool _disposed;

    public string DeviceId { get; }
    public BrightnessControlMethod Method => BrightnessControlMethod.DdcCi;
    public int? LastKnownBrightness { get; private set; }

    public DdcCiBrightnessChannel(
        string deviceId,
        SafePhysicalMonitorHandle handle,
        bool supportsHighLevel,
        bool supportsLowLevel,
        uint minBrightness,
        uint maxBrightness,
        int initialBrightness,
        ILogger logger)
    {
        DeviceId = deviceId;
        _handle = handle;
        _supportsHighLevel = supportsHighLevel;
        _supportsLowLevel = supportsLowLevel;
        _minBrightness = minBrightness;
        _maxBrightness = maxBrightness > minBrightness ? maxBrightness : 100;
        LastKnownBrightness = Math.Clamp(initialBrightness, 0, 100);
        _logger = logger;
    }

    public bool TryGetBrightness(out int brightness)
    {
        lock (_lock)
        {
            brightness = 0;
            if (_disposed || _handle.IsClosed)
                return false;

            if (_supportsHighLevel && TryGetHighLevel(_handle, out uint min, out uint cur, out uint max))
            {
                _minBrightness = min;
                _maxBrightness = max;
                brightness = BrightnessHelper.NormalizeRawBrightness(min, cur, max);
                LastKnownBrightness = brightness;
                return true;
            }

            if (_supportsLowLevel && TryGetLowLevel(_handle, out uint lCur, out uint lMax))
            {
                _minBrightness = 0;
                _maxBrightness = lMax;
                brightness = BrightnessHelper.NormalizeRawBrightness(0, lCur, lMax);
                LastKnownBrightness = brightness;
                return true;
            }

            return false;
        }
    }

    public bool TrySetBrightness(int brightness)
    {
        lock (_lock)
        {
            if (_disposed || _handle.IsClosed)
                return false;

            int clamped = Math.Clamp(brightness, 0, 100);
            uint raw = BrightnessHelper.DenormalizeToRawBrightness(clamped, _minBrightness, _maxBrightness);

            if (_supportsHighLevel && TrySetHighLevel(_handle, raw))
            {
                LastKnownBrightness = clamped;
                return true;
            }

            // 低阶 VCP 0x10 写入（作为主通道或高阶失败时的回退通道）
            if ((_supportsLowLevel || _supportsHighLevel) && TrySetLowLevel(_handle, raw))
            {
                LastKnownBrightness = clamped;
                return true;
            }

            _logger.LogDebug("DDC/CI SetBrightness failed for {DeviceId} (target={Target}, raw={Raw})",
                DeviceId, clamped, raw);
            return false;
        }
    }

    public static bool TryGetHighLevel(SafePhysicalMonitorHandle handle, out uint min, out uint current, out uint max)
    {
        min = 0;
        current = 0;
        max = 0;
        if (handle.IsClosed)
            return false;

        try
        {
            if (NativeMethods.GetMonitorBrightness(handle, out min, out current, out max) &&
                min < max && current <= max)
            {
                return true;
            }
        }
        catch
        {
            // 安全降级
        }
        return false;
    }

    public static bool TryGetLowLevel(SafePhysicalMonitorHandle handle, out uint current, out uint max)
    {
        current = 0;
        max = 0;
        if (handle.IsClosed)
            return false;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (NativeMethods.GetVCPFeatureAndVCPFeatureReply(
                        handle, VcpCodeLuminance, out _, out current, out max) &&
                    max > 0 && current <= max)
                {
                    return true;
                }

                uint errorCode = unchecked((uint)Marshal.GetLastWin32Error());
                if (attempt == 0 && IsTransientDdcError(errorCode))
                {
                    Thread.Sleep(50);
                    continue;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    private static bool TrySetHighLevel(SafePhysicalMonitorHandle handle, uint rawValue)
    {
        if (handle.IsClosed)
            return false;

        try
        {
            return NativeMethods.SetMonitorBrightness(handle, rawValue);
        }
        catch
        {
            return false;
        }
    }

    private static bool TrySetLowLevel(SafePhysicalMonitorHandle handle, uint rawValue)
    {
        if (handle.IsClosed)
            return false;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (NativeMethods.SetVCPFeature(handle, VcpCodeLuminance, rawValue))
                    return true;

                uint errorCode = unchecked((uint)Marshal.GetLastWin32Error());
                if (attempt == 0 && IsTransientDdcError(errorCode))
                {
                    Thread.Sleep(50);
                    continue;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    private static bool IsTransientDdcError(uint errorCode) => errorCode is
        NativeTypes.ERROR_GRAPHICS_I2C_ERROR_TRANSMITTING_DATA or
        NativeTypes.ERROR_GRAPHICS_DDCCI_INVALID_MESSAGE_COMMAND or
        NativeTypes.ERROR_GRAPHICS_DDCCI_INVALID_MESSAGE_LENGTH or
        NativeTypes.ERROR_GRAPHICS_DDCCI_INVALID_MESSAGE_CHECKSUM;

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _handle.Dispose();
        }
    }
}

/// <summary>
/// Windows 原生三层亮度通道探测器（参考 Monitorian）。
/// 探测顺序：HDR SDR 白电平 → WMI → DDC/CI（串行信号量 + 超时保护）。
/// </summary>
internal sealed class NativeBrightnessBackendProvider : IBrightnessBackendProvider
{
    private static readonly SemaphoreSlim DdcProbeSemaphore = new(1, 1);
    private const int DdcProbeTimeoutMs = 4000;

    private readonly ILogger<NativeBrightnessBackendProvider> _logger;

    public NativeBrightnessBackendProvider(ILogger<NativeBrightnessBackendProvider> logger)
    {
        _logger = logger;
    }

    private sealed record ActivePathSnapshot(
        string DeviceId,
        string? DeviceInstanceId,
        long AdapterId,
        uint TargetId,
        string? GdiDeviceName,
        bool IsInternal,
        bool IsHdrActive);

    private sealed record WmiMonitorSnapshot(
        string InstanceName,
        byte[] Levels,
        byte CurrentBrightness);

    private sealed record PhysicalMonitorEntry(
        int MonitorIndex,
        string Description,
        SafePhysicalMonitorHandle Handle);

    public async Task<IReadOnlyDictionary<string, IBrightnessChannel>> ProbeActiveChannelsAsync(
        CancellationToken cancellationToken = default)
    {
        var channels = new Dictionary<string, IBrightnessChannel>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var snapshots = EnumerateActivePathSnapshots();
            if (snapshots.Count == 0)
                return channels;

            // 先一次性枚举 WMI 亮度设备（速度快且无句柄依赖）
            var wmiMonitors = EnumerateWmiMonitors();

            // 预备每台显示器的 WMI 通道映射（既用于非 HDR 屏幕，也可作 HDR 回退）
            var wmiMatches = new Dictionary<string, WmiMonitorSnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (var snap in snapshots)
            {
                if (string.IsNullOrEmpty(snap.DeviceInstanceId))
                    continue;

                var wmi = wmiMonitors.FirstOrDefault(w =>
                    w.InstanceName.StartsWith(snap.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
                if (wmi != null)
                    wmiMatches[snap.DeviceId] = wmi;
            }

            // 第一层：HDR SDR 白电平
            var remainingForWmiOrDdc = new List<ActivePathSnapshot>();
            foreach (var snap in snapshots)
            {
                if (snap.IsHdrActive &&
                    HdrSdrBrightnessChannel.TryReadSdrWhiteLevel(snap.AdapterId, snap.TargetId, out int pct))
                {
                    IBrightnessChannel? fallback = null;
                    if (wmiMatches.TryGetValue(snap.DeviceId, out var wmiMatch))
                    {
                        fallback = new WmiBrightnessChannel(
                            snap.DeviceId,
                            snap.DeviceInstanceId!,
                            wmiMatch.Levels,
                            wmiMatch.CurrentBrightness,
                            _logger);
                    }

                    channels[snap.DeviceId] = new HdrSdrBrightnessChannel(
                        snap.DeviceId,
                        snap.AdapterId,
                        snap.TargetId,
                        pct,
                        fallback,
                        _logger);
                    continue;
                }

                remainingForWmiOrDdc.Add(snap);
            }

            // 第二层：WMI（笔记本内置屏等）
            var remainingForDdc = new List<ActivePathSnapshot>();
            foreach (var snap in remainingForWmiOrDdc)
            {
                if (wmiMatches.TryGetValue(snap.DeviceId, out var wmiMatch) &&
                    !string.IsNullOrEmpty(snap.DeviceInstanceId))
                {
                    channels[snap.DeviceId] = new WmiBrightnessChannel(
                        snap.DeviceId,
                        snap.DeviceInstanceId,
                        wmiMatch.Levels,
                        wmiMatch.CurrentBrightness,
                        _logger);
                    continue;
                }

                remainingForDdc.Add(snap);
            }

            // 第三层：DDC/CI（外接显示器）
            if (remainingForDdc.Count > 0)
            {
                await ProbeDdcChannelsAsync(remainingForDdc, channels, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ProbeActiveChannelsAsync encountered an unexpected error");
        }

        return channels;
    }

    private List<ActivePathSnapshot> EnumerateActivePathSnapshots()
    {
        var result = new List<ActivePathSnapshot>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            int err = NativeMethods.GetDisplayConfigBufferSizes(
                NativeTypes.QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount);
            if (err != NativeTypes.ERROR_SUCCESS || pathCount == 0)
                return result;

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            err = NativeMethods.QueryDisplayConfig(
                NativeTypes.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (err != NativeTypes.ERROR_SUCCESS)
                return result;

            for (int i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                var targetReq = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = NativeTypes.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = path.targetInfo.adapterId,
                        id = path.targetInfo.id
                    }
                };

                string devicePath = string.Empty;
                uint outputTech = path.targetInfo.outputTechnology;
                if (NativeMethods.DisplayConfigGetDeviceInfo(ref targetReq) == NativeTypes.ERROR_SUCCESS)
                {
                    devicePath = targetReq.monitorDevicePath ?? string.Empty;
                    outputTech = targetReq.outputTechnology;
                }

                string deviceId = !string.IsNullOrEmpty(devicePath)
                    ? devicePath
                    : $"{path.targetInfo.adapterId}:{path.targetInfo.id}";

                if (!seen.Add(deviceId))
                    continue;

                string? gdiDeviceName = GetSourceGdiDeviceName(path.sourceInfo.adapterId, path.sourceInfo.id);
                bool isInternal =
                    outputTech == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL ||
                    outputTech == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED ||
                    outputTech == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED_WIN ||
                    outputTech == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED ||
                    outputTech == NativeTypes.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED_WIN;

                bool isHdrActive = QueryIsHdrActive(path.targetInfo.adapterId, path.targetInfo.id);

                result.Add(new ActivePathSnapshot(
                    DeviceId: deviceId,
                    DeviceInstanceId: BrightnessHelper.ExtractDeviceInstanceId(devicePath),
                    AdapterId: path.targetInfo.adapterId,
                    TargetId: path.targetInfo.id,
                    GdiDeviceName: gdiDeviceName,
                    IsInternal: isInternal,
                    IsHdrActive: isHdrActive));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "EnumerateActivePathSnapshots failed");
        }

        return result;
    }

    private static string? GetSourceGdiDeviceName(long adapterId, uint sourceId)
    {
        try
        {
            var req = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = NativeTypes.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                    adapterId = adapterId,
                    id = sourceId
                }
            };

            if (NativeMethods.DisplayConfigGetDeviceInfo(ref req) == NativeTypes.ERROR_SUCCESS &&
                !string.IsNullOrWhiteSpace(req.viewGdiDeviceName))
            {
                return req.viewGdiDeviceName;
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    private static bool QueryIsHdrActive(long adapterId, uint targetId)
    {
        try
        {
            var req2 = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = NativeTypes.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>(),
                    adapterId = adapterId,
                    id = targetId
                }
            };

            if (NativeMethods.DisplayConfigGetDeviceInfo(ref req2) == NativeTypes.ERROR_SUCCESS)
            {
                return req2.activeColorMode == NativeTypes.DISPLAYCONFIG_ADVANCED_COLOR_MODE_HDR ||
                       (req2.HighDynamicRangeSupported && req2.HighDynamicRangeUserEnabled);
            }

            var req1 = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = NativeTypes.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(),
                    adapterId = adapterId,
                    id = targetId
                }
            };

            if (NativeMethods.DisplayConfigGetDeviceInfo(ref req1) == NativeTypes.ERROR_SUCCESS)
            {
                return req1.AdvancedColorSupported && req1.AdvancedColorEnabled;
            }
        }
        catch
        {
            // ignore
        }

        return false;
    }

    private List<WmiMonitorSnapshot> EnumerateWmiMonitors()
    {
        var list = new List<WmiMonitorSnapshot>();
        try
        {
            using var @class = new ManagementClass(@"root\wmi", "WmiMonitorBrightness", null);
            using var instances = @class.GetInstances();
            using var enumerator = instances.GetEnumerator();

            while (true)
            {
                try
                {
                    if (!enumerator.MoveNext())
                        break;
                }
                catch (Exception ex)
                {
                    // 系统刚唤醒时枚举 WmiMonitorBrightness 可能抛 CallCanceled/NotSupported
                    _logger.LogDebug(ex, "WMI WmiMonitorBrightness enumeration stopped early");
                    break;
                }

                using var instance = (ManagementObject)enumerator.Current;
                var instanceName = instance.GetPropertyValue("InstanceName") as string;
                var levels = instance.GetPropertyValue("Level") as byte[];
                if (string.IsNullOrWhiteSpace(instanceName) || levels is not { Length: > 0 })
                    continue;

                byte current = Convert.ToByte(instance.GetPropertyValue("CurrentBrightness"));
                list.Add(new WmiMonitorSnapshot(instanceName, levels, current));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "WMI WmiMonitorBrightness query unavailable");
        }

        return list;
    }

    private async Task ProbeDdcChannelsAsync(
        List<ActivePathSnapshot> candidates,
        Dictionary<string, IBrightnessChannel> channels,
        CancellationToken cancellationToken)
    {
        var hMonitorMap = EnumerateHMonitorsByGdiName();
        if (hMonitorMap.Count == 0)
            return;

        // 按 GDI 设备名分组（正常扩展模式 1:1，Clone 模式可能 N:1）
        foreach (var group in candidates
                     .Where(c => !string.IsNullOrEmpty(c.GdiDeviceName))
                     .GroupBy(c => c.GdiDeviceName!, StringComparer.OrdinalIgnoreCase))
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            if (!hMonitorMap.TryGetValue(group.Key, out IntPtr hMonitor))
                continue;

            var physicalMonitors = EnumeratePhysicalMonitors(hMonitor);
            if (physicalMonitors.Count == 0)
                continue;

            var groupPaths = group.ToList();
            var pairs = MatchPathsToPhysicalMonitors(group.Key, groupPaths, physicalMonitors);

            // 立即释放未匹配的物理句柄
            var matchedHandles = new HashSet<SafePhysicalMonitorHandle>(pairs.Select(p => p.Physical.Handle));
            foreach (var pm in physicalMonitors)
            {
                if (!matchedHandles.Contains(pm.Handle))
                    pm.Handle.Dispose();
            }

            foreach (var (snap, physical) in pairs)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    physical.Handle.Dispose();
                    continue;
                }

                // 串行探测 DDC/CI 能力，避免并发调用 dxva2.dll 互相拖慢或死锁（参考 Monitorian）
                var channel = await ProbeSingleDdcMonitorAsync(snap.DeviceId, physical.Handle, cancellationToken);
                if (channel != null)
                {
                    channels[snap.DeviceId] = channel;
                }
            }
        }
    }

    private Dictionary<string, IntPtr> EnumerateHMonitorsByGdiName()
    {
        var map = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        try
        {
            NativeMethods.EnumDisplayMonitors(
                IntPtr.Zero,
                IntPtr.Zero,
                (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
                {
                    var info = MONITORINFOEXW.Create();
                    if (NativeMethods.GetMonitorInfoW(hMonitor, ref info) &&
                        !string.IsNullOrWhiteSpace(info.szDevice))
                    {
                        map[info.szDevice] = hMonitor;
                    }
                    return true;
                },
                IntPtr.Zero);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "EnumDisplayMonitors failed");
        }
        return map;
    }

    private List<PhysicalMonitorEntry> EnumeratePhysicalMonitors(IntPtr hMonitor)
    {
        var result = new List<PhysicalMonitorEntry>();
        try
        {
            if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
                return result;

            var array = new PHYSICAL_MONITOR[count];
            if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, array))
                return result;

            for (int i = 0; i < array.Length; i++)
            {
                result.Add(new PhysicalMonitorEntry(
                    MonitorIndex: i,
                    Description: array[i].szPhysicalMonitorDescription ?? string.Empty,
                    Handle: new SafePhysicalMonitorHandle(array[i].hPhysicalMonitor)));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "EnumeratePhysicalMonitors failed");
        }
        return result;
    }

    private static List<(ActivePathSnapshot Path, PhysicalMonitorEntry Physical)> MatchPathsToPhysicalMonitors(
        string gdiDeviceName,
        List<ActivePathSnapshot> paths,
        List<PhysicalMonitorEntry> physicals)
    {
        var pairs = new List<(ActivePathSnapshot, PhysicalMonitorEntry)>();

        if (paths.Count == 1 && physicals.Count == 1)
        {
            pairs.Add((paths[0], physicals[0]));
            return pairs;
        }

        // 多屏共享 HMONITOR（例如 Clone 复制模式）：通过 EnumDisplayDevices 匹配 DeviceInstanceId 与顺序/描述
        var gdiMonitors = EnumerateActiveGdiSubMonitors(gdiDeviceName);
        var usedPhysicalIndices = new HashSet<int>();

        foreach (var path in paths)
        {
            int matchedIndex = -1;
            if (!string.IsNullOrEmpty(path.DeviceInstanceId))
            {
                var gdiSub = gdiMonitors.FirstOrDefault(m =>
                    string.Equals(m.DeviceInstanceId, path.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
                if (gdiSub != null)
                {
                    // 优先按 MonitorIndex + Description 匹配
                    for (int i = 0; i < physicals.Count; i++)
                    {
                        if (usedPhysicalIndices.Contains(i)) continue;
                        if (physicals[i].MonitorIndex == gdiSub.MonitorIndex &&
                            string.Equals(physicals[i].Description, gdiSub.Description, StringComparison.OrdinalIgnoreCase))
                        {
                            matchedIndex = i;
                            break;
                        }
                    }

                    // 退化按 MonitorIndex 匹配
                    if (matchedIndex < 0 && gdiSub.MonitorIndex < physicals.Count && !usedPhysicalIndices.Contains(gdiSub.MonitorIndex))
                    {
                        matchedIndex = gdiSub.MonitorIndex;
                    }
                }
            }

            if (matchedIndex >= 0)
            {
                usedPhysicalIndices.Add(matchedIndex);
                pairs.Add((path, physicals[matchedIndex]));
            }
        }

        // 兜底：对仍未匹配且剩余唯一的项按顺序配对
        foreach (var path in paths.Where(p => pairs.All(x => x.Item1.DeviceId != p.DeviceId)))
        {
            for (int i = 0; i < physicals.Count; i++)
            {
                if (!usedPhysicalIndices.Contains(i))
                {
                    usedPhysicalIndices.Add(i);
                    pairs.Add((path, physicals[i]));
                    break;
                }
            }
        }

        return pairs;
    }

    private sealed record GdiSubMonitor(int MonitorIndex, string? DeviceInstanceId, string Description);

    private static List<GdiSubMonitor> EnumerateActiveGdiSubMonitors(string gdiDeviceName)
    {
        var list = new List<GdiSubMonitor>();
        try
        {
            int activeIdx = 0;
            for (uint j = 0; j < 16; j++)
            {
                var dev = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!NativeMethods.EnumDisplayDevices(gdiDeviceName, j, ref dev, NativeTypes.EDD_GET_DEVICE_INTERFACE_NAME))
                    break;

                if ((dev.StateFlags & NativeTypes.DISPLAY_DEVICE_ACTIVE) == 0)
                    continue;

                list.Add(new GdiSubMonitor(
                    MonitorIndex: activeIdx++,
                    DeviceInstanceId: BrightnessHelper.ExtractDeviceInstanceId(dev.DeviceID),
                    Description: dev.DeviceString ?? string.Empty));
            }
        }
        catch
        {
            // ignore
        }
        return list;
    }

    private async Task<DdcCiBrightnessChannel?> ProbeSingleDdcMonitorAsync(
        string deviceId,
        SafePhysicalMonitorHandle handle,
        CancellationToken cancellationToken)
    {
        bool lockAcquired = false;
        try
        {
            lockAcquired = await DdcProbeSemaphore.WaitAsync(DdcProbeTimeoutMs, cancellationToken);
            if (!lockAcquired)
            {
                _logger.LogWarning("Timed out waiting for DDC/CI probe lock for {DeviceId}", deviceId);
                handle.Dispose();
                return null;
            }

            // 注意所有权安全：探测在独立 Task 中执行，若超时取消，由探测 Task 在结束时自行 Dispose handle，
            // 绝不在 native P/Invoke 仍在执行期间从外部释放 handle。
            int timedOutFlag = 0;

            var probeTask = Task.Run(() =>
            {
                try
                {
                    var channel = ProbeDdcMonitorSync(deviceId, handle);
                    if (Volatile.Read(ref timedOutFlag) != 0)
                    {
                        channel?.Dispose();
                        if (channel == null) handle.Dispose();
                        return null;
                    }
                    if (channel == null)
                        handle.Dispose();
                    return channel;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "DDC/CI probe threw for {DeviceId}", deviceId);
                    handle.Dispose();
                    return null;
                }
            });

            var delayTask = Task.Delay(DdcProbeTimeoutMs, cancellationToken);
            var completed = await Task.WhenAny(probeTask, delayTask);
            if (completed == probeTask)
            {
                return await probeTask;
            }

            Interlocked.Exchange(ref timedOutFlag, 1);
            _logger.LogWarning("DDC/CI capability probe timed out ({Timeout}ms) for {DeviceId}",
                DdcProbeTimeoutMs, deviceId);
            return null;
        }
        catch (OperationCanceledException)
        {
            handle.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "ProbeSingleDdcMonitorAsync failed for {DeviceId}", deviceId);
            handle.Dispose();
            return null;
        }
        finally
        {
            if (lockAcquired)
                DdcProbeSemaphore.Release();
        }
    }

    private DdcCiBrightnessChannel? ProbeDdcMonitorSync(string deviceId, SafePhysicalMonitorHandle handle)
    {
        // 直接实测亮度读取，避免调用 CapabilitiesRequestAndCapabilitiesReply 传输整段 MCCS 字符串
        // （该操作在部分显示器/电视上经 I2C 需耗时数秒甚至超时）。
        bool highLevelWorks = false;
        bool lowLevelWorks = false;
        uint min = 0, current = 0, max = 100;

        // 1. 优先尝试高阶 GetMonitorBrightness（单次快速读取，同时拿到硬件真实 min/max）
        if (DdcCiBrightnessChannel.TryGetHighLevel(handle, out uint hMin, out uint hCur, out uint hMax))
        {
            highLevelWorks = true;
            min = hMin;
            current = hCur;
            max = hMax;
        }

        // 2. 高阶失败时回退到低阶 VCP 0x10 (Luminance) 实测读取
        if (!highLevelWorks && DdcCiBrightnessChannel.TryGetLowLevel(handle, out uint lCur, out uint lMax))
        {
            lowLevelWorks = true;
            min = 0;
            current = lCur;
            max = lMax;
        }

        if (!highLevelWorks && !lowLevelWorks)
        {
            _logger.LogDebug("Monitor {DeviceId} does not support DDC/CI brightness", deviceId);
            return null;
        }

        int initialPct = BrightnessHelper.NormalizeRawBrightness(min, current, max);
        _logger.LogInformation(
            "DDC/CI brightness enabled for {DeviceId} (high={High}, low={Low}, range={Min}..{Max}, current={Pct}%)",
            deviceId, highLevelWorks, lowLevelWorks, min, max, initialPct);

        return new DdcCiBrightnessChannel(
            deviceId,
            handle,
            supportsHighLevel: highLevelWorks,
            supportsLowLevel: lowLevelWorks,
            minBrightness: min,
            maxBrightness: max,
            initialBrightness: initialPct,
            logger: _logger);
    }
}

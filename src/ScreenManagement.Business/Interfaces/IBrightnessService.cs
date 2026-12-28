using ScreenManagement.Business.Models;

namespace ScreenManagement.Business.Interfaces;

/// <summary>单台显示器的亮度能力与当前状态快照</summary>
public sealed record BrightnessCapability(
    bool IsSupported,
    BrightnessControlMethod Method,
    int? CurrentBrightness,
    string? UnsupportedReason = null)
{
    public static BrightnessCapability Unsupported(string reason) =>
        new(false, BrightnessControlMethod.None, null, reason);
}

/// <summary>
/// 显示器亮度控制服务（参考 Monitorian 三层降级链路：HDR SDR 白电平 → WMI → DDC/CI）。
/// 所有接口均为强鲁棒实现：不支持、未激活、已断开或硬件通信失败时安全跳过并返回 false/null，不抛出异常。
/// </summary>
public interface IBrightnessService : IDisposable
{
    /// <summary>重新探测所有当前活动显示器的亮度控制通道与当前亮度</summary>
    Task RefreshCapabilitiesAsync(CancellationToken cancellationToken = default);

    /// <summary>获取指定显示器已探测到的亮度能力快照（实时探测结果）</summary>
    BrightnessCapability GetCapability(string deviceId);

    /// <summary>读取指定显示器当前亮度百分比（0–100），不支持或读取失败返回 null</summary>
    Task<int?> GetBrightnessAsync(string deviceId);

    /// <summary>设置指定显示器亮度百分比（0–100），不支持或写入失败安全跳过并返回 false</summary>
    Task<bool> SetBrightnessAsync(string deviceId, int brightness);

    /// <summary>某台显示器亮度成功变更后触发</summary>
    event EventHandler<(string DeviceId, int Brightness)>? BrightnessChanged;
}

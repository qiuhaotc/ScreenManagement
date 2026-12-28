namespace ScreenManagement.Business.Models;

/// <summary>显示器信息</summary>
public class DisplayInfo
{
    /// <summary>设备唯一标识</summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>显示名称（如 "DELL U2723QE"）</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>是否为主显示器</summary>
    public bool IsPrimary { get; set; }

    /// <summary>是否为内置显示器（笔记本屏幕）</summary>
    public bool IsInternal { get; set; }

    /// <summary>当前显示模式下是否处于激活状态（未激活表示物理已连接但当前被禁用）</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>是否支持 HDR</summary>
    public bool SupportsHdr { get; set; }

    /// <summary>HDR 当前是否启用</summary>
    public bool HdrEnabled { get; set; }

    /// <summary>是否支持亮度调节（未启用显示器若历史缓存已知支持则为 true）</summary>
    public bool SupportsBrightness { get; set; }

    /// <summary>亮度支持状态是否来自历史缓存（当前显示器未启用时）</summary>
    public bool IsBrightnessCapabilityCached { get; set; }

    /// <summary>不支持亮度调节或不可控时的原因说明</summary>
    public string? BrightnessUnsupportedReason { get; set; }

    /// <summary>当前亮度百分比（0–100，不支持或未知时为 null）</summary>
    public int? CurrentBrightness { get; set; }

    /// <summary>当前生效的亮度控制通道类型</summary>
    public BrightnessControlMethod BrightnessMethod { get; set; }

    /// <summary>当前绑定的亮度曲线 ID（无曲线绑定时为 null）</summary>
    public string? ActiveBrightnessCurveId { get; set; }

    /// <summary>当前绑定的亮度曲线名称（供界面展示）</summary>
    public string? ActiveBrightnessCurveName { get; set; }

    /// <summary>显示器区域</summary>
    public Rect Bounds { get; set; }

    /// <summary>水平分辨率</summary>
    public int ResolutionX { get; set; }

    /// <summary>垂直分辨率</summary>
    public int ResolutionY { get; set; }

    /// <summary>刷新率（Hz × 1000，如 60000 = 60Hz）</summary>
    public uint RefreshRate { get; set; }

    /// <summary>适配器 ID（Windows 内部使用）</summary>
    public uint AdapterId { get; set; }

    /// <summary>源 ID（Windows 内部使用）</summary>
    public uint SourceId { get; set; }
}

/// <summary>矩形区域</summary>
public struct Rect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;

    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

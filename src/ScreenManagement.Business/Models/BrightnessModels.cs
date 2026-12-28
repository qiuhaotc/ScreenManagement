namespace ScreenManagement.Business.Models;

/// <summary>显示器亮度控制底层通道类型</summary>
public enum BrightnessControlMethod
{
    /// <summary>不支持亮度调节</summary>
    None = 0,

    /// <summary>HDR 启用时的 SDR 白电平调节（CCD API）</summary>
    HdrSdrWhiteLevel = 1,

    /// <summary>WMI / MSMonitorClass（内置屏等）</summary>
    Wmi = 2,

    /// <summary>DDC/CI（外接显示器）</summary>
    DdcCi = 3
}

/// <summary>亮度配置模式</summary>
public enum BrightnessMode
{
    /// <summary>调整到固定亮度值</summary>
    Fixed = 0,

    /// <summary>按 24 小时亮度曲线自动调节</summary>
    Curve = 1
}

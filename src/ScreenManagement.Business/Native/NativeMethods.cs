using System.Runtime.InteropServices;
using System.Text;

namespace ScreenManagement.Business.Native;

/// <summary>Windows API P/Invoke 声明</summary>
public static class NativeMethods
{
    private const string User32 = "user32.dll";
    private const string Gdi32 = "gdi32.dll";
    private const string Dxva2 = "dxva2.dll";

    // ══════════════════════════════════════════════
    // 显示配置 API (CCD)
    // ══════════════════════════════════════════════

    /// <summary>获取 QueryDisplayConfig 所需的缓冲区大小</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    /// <summary>查询当前显示配置（含拓扑 ID，用于 QDC_DATABASE_CURRENT）</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [In, Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [In, Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        out uint currentTopologyId);

    /// <summary>查询当前显示配置（拓扑 ID 传 IntPtr.Zero，用于 QDC_ONLY_ACTIVE_PATHS）</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [In, Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [In, Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    /// <summary>设置显示配置</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int SetDisplayConfig(
        uint numPathArrayElements,
        [In] DISPLAYCONFIG_PATH_INFO[]? pathArray,
        uint numModeInfoArrayElements,
        [In] DISPLAYCONFIG_MODE_INFO[]? modeInfoArray,
        uint flags);

    /// <summary>获取显示设备信息</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigGetDeviceInfo(
        ref DISPLAYCONFIG_DEVICE_INFO_HEADER requestPacket);

    /// <summary>获取目标显示器名称信息</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigGetDeviceInfo(
        ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    /// <summary>获取源显示设备名称（如 \\.\DISPLAY1）</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigGetDeviceInfo(
        ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    /// <summary>获取 HDR 模式下 SDR 内容白电平</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigGetDeviceInfo(
        ref DISPLAYCONFIG_SDR_WHITE_LEVEL requestPacket);

    /// <summary>获取高级颜色（HDR）信息</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigGetDeviceInfo(
        ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO requestPacket);

    /// <summary>获取高级颜色信息 v2（含独立 HDR 标志，Windows 10 2004+）</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigGetDeviceInfo(
        ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 requestPacket);

    /// <summary>设置显示设备信息</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigSetDeviceInfo(
        ref DISPLAYCONFIG_DEVICE_INFO_HEADER requestPacket);

    /// <summary>设置 HDR 模式下的 SDR 内容白电平</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigSetDeviceInfo(
        ref DISPLAYCONFIG_SET_SDR_WHITE_LEVEL requestPacket);

    /// <summary>设置高级颜色（HDR）状态</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigSetDeviceInfo(
        ref DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE requestPacket);

    /// <summary>设置 HDR 状态（Windows 10 2004+）</summary>
    [DllImport(User32, SetLastError = true)]
    public static extern int DisplayConfigSetDeviceInfo(
        ref DISPLAYCONFIG_SET_HDR_STATE requestPacket);

    // ══════════════════════════════════════════════
    // 全局快捷键 API
    // ══════════════════════════════════════════════

    /// <summary>注册全局热键</summary>
    [DllImport(User32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(
        IntPtr hWnd,
        int id,
        uint fsModifiers,
        uint vk);

    /// <summary>注销全局热键</summary>
    [DllImport(User32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(
        IntPtr hWnd,
        int id);

    // ══════════════════════════════════════════════
    // 显示器枚举 API
    // ══════════════════════════════════════════════


    /// <summary>获取显示器信息（Unicode 精确版本）</summary>
    [DllImport(User32, EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(
        IntPtr hMonitor,
        ref MONITORINFOEXW lpmi);

    // ══════════════════════════════════════════════
    // DDC/CI 显示器亮度控制 API (dxva2.dll)
    // ══════════════════════════════════════════════

    [DllImport(Dxva2, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor,
        out uint pdwNumberOfPhysicalMonitors);

    [DllImport(Dxva2, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor,
        uint dwPhysicalMonitorArraySize,
        [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport(Dxva2, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyPhysicalMonitor(
        IntPtr hMonitor);

    [DllImport(Dxva2, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorCapabilities(
        SafePhysicalMonitorHandle hMonitor,
        out MC_CAPS pdwMonitorCapabilities,
        out uint pdwSupportedColorTemperatures);

    [DllImport(Dxva2, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorBrightness(
        SafePhysicalMonitorHandle hMonitor,
        out uint pdwMinimumBrightness,
        out uint pdwCurrentBrightness,
        out uint pdwMaximumBrightness);

    [DllImport(Dxva2, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetMonitorBrightness(
        SafePhysicalMonitorHandle hMonitor,
        uint dwNewBrightness);

    [DllImport(Dxva2, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCapabilitiesStringLength(
        SafePhysicalMonitorHandle hMonitor,
        out uint pdwCapabilitiesStringLengthInCharacters);

    [DllImport(Dxva2, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CapabilitiesRequestAndCapabilitiesReply(
        SafePhysicalMonitorHandle hMonitor,
        [MarshalAs(UnmanagedType.LPStr)] [Out] StringBuilder pszASCIICapabilitiesString,
        uint dwCapabilitiesStringLengthInCharacters);

    [DllImport(Dxva2, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVCPFeatureAndVCPFeatureReply(
        SafePhysicalMonitorHandle hMonitor,
        byte bVCPCode,
        out MC_VCP_CODE_TYPE pvct,
        out uint pdwCurrentValue,
        out uint pdwMaximumValue);

    [DllImport(Dxva2, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetVCPFeature(
        SafePhysicalMonitorHandle hMonitor,
        byte bVCPCode,
        uint dwNewValue);
    /// <summary>枚举显示设备</summary>
    [DllImport(User32, CharSet = CharSet.Ansi, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumDisplayDevices(
        string? lpDevice,
        uint iDevNum,
        ref DISPLAY_DEVICE lpDisplayDevice,
        uint dwFlags);

    /// <summary>获取显示器信息</summary>
    [DllImport(User32, CharSet = CharSet.Ansi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfo(
        IntPtr hMonitor,
        ref MONITORINFOEX lpmi);

    /// <summary>枚举显示器回调委托</summary>
    public delegate bool MonitorEnumDelegate(
        IntPtr hMonitor,
        IntPtr hdcMonitor,
        ref RECT lprcMonitor,
        IntPtr dwData);

    /// <summary>枚举所有显示器</summary>
    [DllImport(User32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumDisplayMonitors(
        IntPtr hdc,
        IntPtr lprcClip,
        MonitorEnumDelegate lpfnEnum,
        IntPtr dwData);

    /// <summary>获取设备上下文</summary>
    [DllImport(User32)]
    public static extern IntPtr CreateDC(
        string lpszDriver,
        string? lpszDevice,
        string? lpszOutput,
        IntPtr lpInitData);

    /// <summary>删除设备上下文</summary>
    [DllImport(User32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(IntPtr hdc);

    // ══════════════════════════════════════════════
    // 窗口消息
    // ══════════════════════════════════════════════

    /// <summary>发送消息到窗口</summary>
    [DllImport(User32)]
    public static extern IntPtr SendMessage(
        IntPtr hWnd,
        uint Msg,
        IntPtr wParam,
        IntPtr lParam);

    /// <summary>查找窗口</summary>
    [DllImport(User32, CharSet = CharSet.Auto)]
    public static extern IntPtr FindWindow(
        string? lpClassName,
        string? lpWindowName);

    /// <summary>设置窗口为前台窗口</summary>
    [DllImport(User32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    // ══════════════════════════════════════════════
    // 驱动通知
    // ══════════════════════════════════════════════

    /// <summary>注册设备通知</summary>
    [DllImport(User32, CharSet = CharSet.Auto, SetLastError = true)]
    public static extern IntPtr RegisterDeviceNotification(
        IntPtr hRecipient,
        IntPtr NotificationFilter,
        uint Flags);

    /// <summary>注销设备通知</summary>
    [DllImport(User32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterDeviceNotification(IntPtr Handle);
}

// ──────────────────────────────────────────────
// 辅助结构体
// ──────────────────────────────────────────────

[StructLayout(LayoutKind.Sequential)]
public struct RECT
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
public struct MONITORINFOEX
{
    public uint cbSize;
    public RECT rcMonitor;
    public RECT rcWork;
    public uint dwFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string szDevice;

    public const uint MONITORINFOF_PRIMARY = 0x00000001;

    public static MONITORINFOEX Create()
    {
        return new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
    }
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct MONITORINFOEXW
{
    public uint cbSize;
    public RECT rcMonitor;
    public RECT rcWork;
    public uint dwFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string szDevice;

    public static MONITORINFOEXW Create()
    {
        return new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
    }
}

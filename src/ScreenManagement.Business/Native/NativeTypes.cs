using System.Runtime.InteropServices;

namespace ScreenManagement.Business.Native;

/// <summary>Windows API 类型定义</summary>
public static class NativeTypes
{
    // ──────────────────────────────────────────────
    // 显示拓扑 ID
    // ──────────────────────────────────────────────
    public const uint DISPLAYCONFIG_TOPOLOGY_INTERNAL = 0x00000001;
    public const uint DISPLAYCONFIG_TOPOLOGY_CLONE = 0x00000002;
    public const uint DISPLAYCONFIG_TOPOLOGY_EXTEND = 0x00000004;
    public const uint DISPLAYCONFIG_TOPOLOGY_EXTERNAL = 0x00000008;

    // ──────────────────────────────────────────────
    // QueryDisplayConfig Flags
    // ──────────────────────────────────────────────
    public const uint QDC_ALL_PATHS = 0x00000001;
    public const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    public const uint QDC_DATABASE_CURRENT = 0x00000004;

    // ──────────────────────────────────────────────
    // SetDisplayConfig Flags
    // ──────────────────────────────────────────────
    public const uint SDC_APPLY = 0x00000080;
    public const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x00000020;
    public const uint SDC_USE_DATABASE_CURRENT = 0x00002000;
    public const uint SDC_TOPOLOGY_INTERNAL = 0x00000001;
    public const uint SDC_TOPOLOGY_CLONE = 0x00000002;
    public const uint SDC_TOPOLOGY_EXTEND = 0x00000004;
    public const uint SDC_TOPOLOGY_EXTERNAL = 0x00000008;

    // ──────────────────────────────────────────────
    // 设备信息类型
    // ──────────────────────────────────────────────
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_PREFERRED_MODE = 3;
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME = 4;
    public const uint DISPLAYCONFIG_DEVICE_INFO_SET_TARGET_PERSISTENCE = 5;
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_BASE_TYPE = 6;
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_SUPPORT_VIRTUAL_RESOLUTION = 7;
    public const uint DISPLAYCONFIG_DEVICE_INFO_SET_SUPPORT_VIRTUAL_RESOLUTION = 8;
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO = 9;
    public const uint DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE = 10;
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL = 11;
    public const uint DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2 = 15;
    public const uint DISPLAYCONFIG_DEVICE_INFO_SET_HDR_STATE = 16;
    /// <summary>设置 HDR 模式下 SDR 内容白电平（参考 Monitorian / Windows 内部 CCD 接口）</summary>
    public const uint DISPLAYCONFIG_DEVICE_INFO_SET_SDR_WHITE_LEVEL = 0xFFFFFFEE;

    // ──────────────────────────────────────────────
    // 高级颜色状态
    // ──────────────────────────────────────────────
    public const uint DISPLAYCONFIG_ADVANCED_COLOR_ENABLED = 1;
    public const uint DISPLAYCONFIG_ADVANCED_COLOR_DISABLED = 0;

    // ──────────────────────────────────────────────
    // 高级颜色模式（DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2.activeColorMode）
    // ──────────────────────────────────────────────
    public const uint DISPLAYCONFIG_ADVANCED_COLOR_MODE_SDR = 0;
    public const uint DISPLAYCONFIG_ADVANCED_COLOR_MODE_WCG = 1;
    public const uint DISPLAYCONFIG_ADVANCED_COLOR_MODE_HDR = 2;

    // ──────────────────────────────────────────────
    // 窗口消息常量
    // ──────────────────────────────────────────────
    public const int WM_HOTKEY = 0x0312;
    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int WM_DEVICECHANGE = 0x0219;
    public const int DBT_DEVICEARRIVAL = 0x8000;
    public const int DBT_DEVICEREMOVECOMPLETE = 0x8004;

    // ──────────────────────────────────────────────
    // 错误码
    // ──────────────────────────────────────────────
    public const int ERROR_SUCCESS = 0;
    public const int ERROR_NOT_SUPPORTED = 50;
    public const int ERROR_HOTKEY_ALREADY_REGISTERED = 1409;
    public const int ERROR_HOTKEY_NOT_REGISTERED = 1419;

    // DDC/CI 错误码（winerror.h）
    public const uint ERROR_GRAPHICS_I2C_ERROR_TRANSMITTING_DATA = 0xC0262582;
    public const uint ERROR_GRAPHICS_DDCCI_VCP_NOT_SUPPORTED = 0xC0262584;
    public const uint ERROR_GRAPHICS_DDCCI_INVALID_DATA = 0xC0262585;
    public const uint ERROR_GRAPHICS_DDCCI_INVALID_MESSAGE_COMMAND = 0xC0262589;
    public const uint ERROR_GRAPHICS_DDCCI_INVALID_MESSAGE_LENGTH = 0xC026258A;
    public const uint ERROR_GRAPHICS_DDCCI_INVALID_MESSAGE_CHECKSUM = 0xC026258B;
    public const uint ERROR_GRAPHICS_MONITOR_NO_LONGER_EXISTS = 0xC026258D;

    // EnumDisplayDevices Flags
    public const uint EDD_GET_DEVICE_INTERFACE_NAME = 0x00000001;
    public const uint DISPLAY_DEVICE_ACTIVE = 0x00000001;

    // ──────────────────────────────────────────────
    // 输出技术类型（用于判断内置/外接显示器）
    // ──────────────────────────────────────────────
    public const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL = 0x80000000;
    public const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED = 0x80000004;
    public const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED_WIN = 11; // wingdi.h eDP
    public const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED = 0x8000000A;
    public const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED_WIN = 13; // wingdi.h UDI embedded

    // 无效的模式索引
    public const uint DISPLAYCONFIG_PATH_MODE_IDX_INVALID = 0xFFFFFFFF;
}

// ──────────────────────────────────────────────
// 结构体定义
// ──────────────────────────────────────────────

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct DISPLAYCONFIG_TARGET_DEVICE_NAME
{
    public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
    public uint flags;
    public uint outputTechnology;
    public ushort edidManufactureId;
    public ushort edidProductCodeId;
    public uint connectorInstance;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
    public string monitorFriendlyDeviceName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string monitorDevicePath;
}

[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_PATH_INFO
{
    public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
    public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
    public uint flags;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct DISPLAYCONFIG_PATH_SOURCE_INFO
{
    public long adapterId; // LUID, Pack=4
    public uint id;
    public uint modeInfoIdx;
    public uint statusFlags;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct DISPLAYCONFIG_PATH_TARGET_INFO
{
    public long adapterId; // LUID, Pack=4
    public uint id;
    public uint modeInfoIdx;
    public uint outputTechnology;
    public uint rotation;
    public uint scaling;
    public DISPLAYCONFIG_RATIONAL refreshRate;
    public uint scanLineOrdering;
    [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public bool targetAvailable;
    public uint statusFlags;
}

[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_RATIONAL
{
    public uint Numerator;
    public uint Denominator;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct DISPLAYCONFIG_MODE_INFO
{
    public uint infoType;
    public uint id;
    public long adapterId; // LUID, Pack=4
    public DISPLAYCONFIG_MODE_INFO_UNION info;
}

[StructLayout(LayoutKind.Explicit)]
public struct DISPLAYCONFIG_MODE_INFO_UNION
{
    [FieldOffset(0)] public DISPLAYCONFIG_TARGET_MODE targetMode;
    [FieldOffset(0)] public DISPLAYCONFIG_SOURCE_MODE sourceMode;
}

[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_TARGET_MODE
{
    public DISPLAYCONFIG_VIDEO_SIGNAL_INFO targetVideoSignalInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_SOURCE_MODE
{
    public uint width;
    public uint height;
    public uint pixelFormat;
    public POINTL position;
}

[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_VIDEO_SIGNAL_INFO
{
    public ulong pixelRate;
    public DISPLAYCONFIG_RATIONAL hSyncFreq;
    public DISPLAYCONFIG_RATIONAL vSyncFreq;
    public DISPLAYCONFIG_2DREGION activeSize;
    public DISPLAYCONFIG_2DREGION totalSize;
    public uint videoStandard;
    public ushort scanLineOrdering;
}

[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_2DREGION
{
    public uint cx;
    public uint cy;
}

[StructLayout(LayoutKind.Sequential)]
public struct POINTL
{
    public int x;
    public int y;
}

// adapterId 是 Windows LUID，底层为 2×4 字节字段（对齐=4）。
// C# long 对齐=8，必须用 Pack=4 追使尺寸与 Windows 结构体匹配。
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct DISPLAYCONFIG_DEVICE_INFO_HEADER
{
    public uint type;
    public uint size;
    public long adapterId; // LUID：LowPart(u32) + HighPart(i32)→共 8 字节，Pack=4 后对齐=4
    public uint id;
}

[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
{
    public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
    // 位域打包在 value 中:
    //   bit0 advancedColorSupported
    //   bit1 advancedColorEnabled
    //   bit2 wideColorEnforced
    //   bit3 advancedColorForceDisabled
    public uint value;
    public uint colorEncoding;
    public uint bitsPerColorChannel;

    public readonly bool AdvancedColorSupported => (value & 0x1) != 0;
    public readonly bool AdvancedColorEnabled => (value & 0x2) != 0;
    public readonly bool WideColorEnforced => (value & 0x4) != 0;
    public readonly bool AdvancedColorForceDisabled => (value & 0x8) != 0;
}

[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE
{
    public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
    public uint state;
}

/// <summary>
/// 高级颜色信息 v2（Windows 10 2004+）。
/// 与 v1 不同，v2 提供独立的 HDR 标志，可区分 HDR 与普通宽色域 (WCG)。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
{
    public DISPLAYCONFIG_DEVICE_INFO_HEADER header;

    // 位域打包在 value 中（v2 布局与 v1 不同）:
    //   bit0  advancedColorSupported
    //   bit1  advancedColorActive
    //   bit2  reserved1
    //   bit3  advancedColorLimitedByPolicy
    //   bit4  highDynamicRangeSupported
    //   bit5  highDynamicRangeUserEnabled
    //   bit6  wideColorSupported
    //   bit7  wideColorUserEnabled
    public uint value;
    public uint colorEncoding;
    public uint bitsPerColorChannel;
    public uint activeColorMode; // DISPLAYCONFIG_ADVANCED_COLOR_MODE: 0=SDR, 1=WCG, 2=HDR

    public readonly bool AdvancedColorSupported => (value & 0x01) != 0;
    public readonly bool AdvancedColorActive => (value & 0x02) != 0;
    public readonly bool HighDynamicRangeSupported => (value & 0x10) != 0;
    public readonly bool HighDynamicRangeUserEnabled => (value & 0x20) != 0;
    public readonly bool WideColorSupported => (value & 0x40) != 0;
    public readonly bool WideColorUserEnabled => (value & 0x80) != 0;
}

/// <summary>设置 HDR 状态（Windows 10 2004+），仅控制 HDR，不影响 WCG。</summary>
[StructLayout(LayoutKind.Sequential)]
public struct DISPLAYCONFIG_SET_HDR_STATE
{
    public DISPLAYCONFIG_DEVICE_INFO_HEADER header;

    // 位域打包在 value 中:
    //   bit0  enableHdr
    public uint value;

    public readonly bool EnableHdr => (value & 0x01) != 0;
}

/// <summary>CCD 源设备名称（获取如 \\.\DISPLAY1 的 GDI 设备名）</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
public struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
{
    public DISPLAYCONFIG_DEVICE_INFO_HEADER header;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string viewGdiDeviceName;
}

/// <summary>查询 HDR 模式下的 SDR 内容白电平（倍数为 80 nits × 1000）</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct DISPLAYCONFIG_SDR_WHITE_LEVEL
{
    public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
    public uint SDRWhiteLevel;
}

/// <summary>设置 HDR 模式下的 SDR 内容白电平（参考 Monitorian）</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct DISPLAYCONFIG_SET_SDR_WHITE_LEVEL
{
    public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
    public uint SDRWhiteLevel;
    public byte flag;
}

/// <summary>dxva2.dll 物理显示器信息</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct PHYSICAL_MONITOR
{
    public IntPtr hPhysicalMonitor;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string szPhysicalMonitorDescription;
}

/// <summary>dxva2.dll 显示器能力标志</summary>
[Flags]
public enum MC_CAPS : uint
{
    MC_CAPS_NONE = 0x00000000,
    MC_CAPS_MONITOR_TECHNOLOGY_TYPE = 0x00000001,
    MC_CAPS_BRIGHTNESS = 0x00000002,
    MC_CAPS_CONTRAST = 0x00000004,
    MC_CAPS_COLOR_TEMPERATURE = 0x00000008
}

/// <summary>dxva2.dll VCP 代码类型</summary>
public enum MC_VCP_CODE_TYPE : uint
{
    MC_MOMENTARY = 0,
    MC_SET_PARAMETER = 1
}

/// <summary>托管安全的物理显示器句柄，确保 DestroyPhysicalMonitor 可靠释放</summary>
public sealed class SafePhysicalMonitorHandle : SafeHandle
{
    public SafePhysicalMonitorHandle(IntPtr handle) : base(IntPtr.Zero, ownsHandle: true)
    {
        this.handle = handle; // 注意：IntPtr.Zero 对物理显示器而言可能是有效句柄值，参考 Monitorian
    }

    public override bool IsInvalid => false;

    protected override bool ReleaseHandle()
    {
        return NativeMethods.DestroyPhysicalMonitor(handle);
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct DISPLAY_DEVICE
{
    public uint cb;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string DeviceName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string DeviceString;
    public uint StateFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string DeviceID;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string DeviceKey;

    public const uint DISPLAY_DEVICE_ACTIVE = 0x00000001;
    public const uint DISPLAY_DEVICE_PRIMARY_DEVICE = 0x00000004;
    public const uint DISPLAY_DEVICE_MIRRORING_DRIVER = 0x00000008;
    public const uint DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x00000001;
}

namespace ScreenManagement.Business.Models;

/// <summary>快捷键动作类型</summary>
public enum HotkeyActionType
{
    SetDisplayMode,    // 切换显示模式
    ToggleHdr,         // 切换 HDR
    CompositeAction,   // 组合动作
    SetBrightness      // 设置亮度（固定值或亮度曲线）
}

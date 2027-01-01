using System.Text.Json.Serialization;

namespace ScreenManagement.Business.Models;

/// <summary>快捷键绑定</summary>
public class HotkeyBinding
{
    /// <summary>唯一标识 (GUID)</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>动作类型</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HotkeyActionType ActionType { get; set; }

    /// <summary>目标显示模式（SetDisplayMode 时使用）</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DisplayMode? TargetMode { get; set; }

    /// <summary>目标显示器 ID（ToggleHdr 时使用）</summary>
    public string? TargetDisplayId { get; set; }

    /// <summary>HDR 目标状态（null=切换当前状态）</summary>
    public bool? HdrTargetState { get; set; }

    /// <summary>亮度配置模式（SetBrightness 时使用：固定值或曲线）</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BrightnessMode? BrightnessMode { get; set; }

    /// <summary>目标固定亮度百分比 0–100（SetBrightness 且 BrightnessMode == Fixed 时使用）</summary>
    public int? TargetBrightness { get; set; }

    /// <summary>目标亮度曲线 ID（SetBrightness 且 BrightnessMode == Curve 时使用）</summary>
    public string? BrightnessCurveId { get; set; }

    /// <summary>多目标显示器 ID 列表（SetBrightness 且 ApplyToAllDisplays == false 时使用）</summary>
    public List<string>? TargetDisplayIds { get; set; }

    /// <summary>是否动态应用于全部支持亮度的显示器（SetBrightness 时使用）</summary>
    public bool ApplyToAllDisplays { get; set; }

    /// <summary>设置亮度前的最小延迟秒数</summary>
    public const int MinBrightnessDelaySeconds = 1;

    /// <summary>设置亮度前的最大延迟秒数</summary>
    public const int MaxBrightnessDelaySeconds = 10;

    /// <summary>设置亮度前的默认延迟秒数（等待显示器开启并可被检测）</summary>
    public const int DefaultBrightnessDelaySeconds = 5;

    /// <summary>设置亮度前的延迟秒数（SetBrightness 时使用；null 表示使用默认值 5 秒，范围 1–10）</summary>
    public int? BrightnessDelaySeconds { get; set; }

    /// <summary>获取经过范围约束（1–10 秒，默认 5 秒）的亮度延迟秒数</summary>
    public int GetBrightnessDelaySeconds() =>
        Math.Clamp(
            BrightnessDelaySeconds ?? DefaultBrightnessDelaySeconds,
            MinBrightnessDelaySeconds,
            MaxBrightnessDelaySeconds);

    /// <summary>修饰键（ModifierKeys 位标志）</summary>
    public ModifierKeys Modifiers { get; set; }

    /// <summary>虚拟键码</summary>
    public uint Key { get; set; }

    /// <summary>自定义名称（显示在列表和托盘菜单中）</summary>
    public string? Name { get; set; }

    /// <summary>是否启用</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>子动作列表（组合动作时使用）</summary>
    public List<HotkeyBinding>? SubActions { get; set; }

    /// <summary>是否为组合动作</summary>
    [JsonIgnore]
    public bool IsComposite => ActionType == HotkeyActionType.CompositeAction;
}

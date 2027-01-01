using System.Text.Json.Serialization;

namespace ScreenManagement.Business.Models;

/// <summary>应用配置</summary>
public class AppConfig
{
    /// <summary>快捷键绑定列表</summary>
    public List<HotkeyBinding> HotkeyBindings { get; set; } = new();

    /// <summary>是否开机自启</summary>
    public bool AutoStart { get; set; }

    /// <summary>启动时最小化到托盘</summary>
    public bool StartMinimized { get; set; } = false;

    /// <summary>是否显示切换通知</summary>
    public bool ShowNotifications { get; set; } = true;

    /// <summary>界面语言</summary>
    public string Language { get; set; } = "zh-CN";

    /// <summary>快捷键触发时，若当前已是目标状态则恢复之前状态（默认开启）</summary>
    public bool EnableStateRestore { get; set; } = true;

    /// <summary>快捷键设置窗口上次的窗口大小（未记录时使用默认大小）</summary>
    public WindowSizeConfig HotkeySettingsWindowSize { get; set; } = new();

    /// <summary>亮度曲线与节律设置窗口上次的窗口大小（未记录时使用默认大小）</summary>
    public WindowSizeConfig BrightnessCurveWindowSize { get; set; } = new();

    /// <summary>主窗口上次的窗口大小（未记录时使用默认大小）</summary>
    public WindowSizeConfig MainWindowSize { get; set; } = new();

    /// <summary>快捷键编辑弹窗上次的窗口大小（未记录时使用默认大小）</summary>
    public WindowSizeConfig HotkeyEditWindowSize { get; set; } = new();

    /// <summary>最小亮度自动调节周期（分钟）</summary>
    public const int MinBrightnessUpdateIntervalMinutes = 1;

    /// <summary>最大亮度自动调节周期（分钟）</summary>
    public const int MaxBrightnessUpdateIntervalMinutes = 60;

    /// <summary>默认亮度自动调节周期（分钟）</summary>
    public const int DefaultBrightnessUpdateIntervalMinutes = 15;

    /// <summary>亮度曲线预设库（包含内置默认节律曲线及用户自定义曲线）</summary>
    public List<BrightnessCurve> BrightnessCurves { get; set; } = new() { BrightnessCurve.CreateDefault() };

    /// <summary>亮度曲线自动调节周期（1–60 分钟，默认 15 分钟）</summary>
    public int BrightnessUpdateIntervalMinutes { get; set; } = DefaultBrightnessUpdateIntervalMinutes;

    /// <summary>持久化的亮度运行态（重启/开机自启后自动恢复节律亮度）</summary>
    public BrightnessRuntimeConfig BrightnessRuntime { get; set; } = new();

    /// <summary>按 DeviceId 持久化的显示器亮度支持能力缓存（便于单屏模式下预配置其他显示器）</summary>
    public Dictionary<string, bool> BrightnessCapabilityCache { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>确保亮度相关配置包含默认值并满足约束（兼容旧版本 config.json）</summary>
    public void EnsureDefaults()
    {
        HotkeyBindings ??= new List<HotkeyBinding>();
        BrightnessCurves ??= new List<BrightnessCurve>();
        HotkeySettingsWindowSize = NormalizeWindowSize(HotkeySettingsWindowSize);
        BrightnessCurveWindowSize = NormalizeWindowSize(BrightnessCurveWindowSize);
        MainWindowSize = NormalizeWindowSize(MainWindowSize);
        HotkeyEditWindowSize = NormalizeWindowSize(HotkeyEditWindowSize);

        var builtIn = BrightnessCurves.FirstOrDefault(c =>
            string.Equals(c.Id, BrightnessCurve.DefaultCurveId, StringComparison.OrdinalIgnoreCase));
        if (builtIn == null)
        {
            BrightnessCurves.Insert(0, BrightnessCurve.CreateDefault());
        }
        else
        {
            builtIn.IsBuiltIn = true;
            if (string.IsNullOrWhiteSpace(builtIn.Name))
                builtIn.Name = BrightnessCurve.DefaultCurveName;
            if (builtIn.Points == null || builtIn.Points.Count < 2)
                builtIn.Points = BrightnessCurve.CreateDefaultPoints();
        }

        foreach (var curve in BrightnessCurves)
        {
            if (string.IsNullOrWhiteSpace(curve.Id))
                curve.Id = Guid.NewGuid().ToString();
            if (string.IsNullOrWhiteSpace(curve.Name))
                curve.Name = "自定义曲线";
            if (curve.Points == null || curve.Points.Count < 2)
                curve.Points = BrightnessCurve.CreateDefaultPoints();
        }

        BrightnessUpdateIntervalMinutes = Math.Clamp(
            BrightnessUpdateIntervalMinutes <= 0
                ? DefaultBrightnessUpdateIntervalMinutes
                : BrightnessUpdateIntervalMinutes,
            MinBrightnessUpdateIntervalMinutes,
            MaxBrightnessUpdateIntervalMinutes);

        BrightnessRuntime ??= new BrightnessRuntimeConfig();
        BrightnessRuntime.DisplayAssignments = BrightnessRuntime.DisplayAssignments == null
            ? new Dictionary<string, DisplayBrightnessAssignment>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, DisplayBrightnessAssignment>(
                BrightnessRuntime.DisplayAssignments,
                StringComparer.OrdinalIgnoreCase);

        BrightnessCapabilityCache = BrightnessCapabilityCache == null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(BrightnessCapabilityCache, StringComparer.OrdinalIgnoreCase);
    }

    private static WindowSizeConfig NormalizeWindowSize(WindowSizeConfig? size) =>
        size is { HasValidSize: true } ? size : new WindowSizeConfig();

    /// <summary>查找指定曲线；未找到时回退到内置默认曲线</summary>
    public BrightnessCurve GetBrightnessCurveOrDefault(string? curveId)
    {
        EnsureDefaults();

        if (!string.IsNullOrWhiteSpace(curveId))
        {
            var found = BrightnessCurves.FirstOrDefault(c =>
                string.Equals(c.Id, curveId, StringComparison.OrdinalIgnoreCase));
            if (found != null)
                return found;
        }

        return BrightnessCurves.First(c =>
            string.Equals(c.Id, BrightnessCurve.DefaultCurveId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>创建默认配置</summary>
    public static AppConfig CreateDefault()
    {
        var config = new AppConfig
        {
            HotkeyBindings = new List<HotkeyBinding>(),
            AutoStart = false,
            StartMinimized = false,
            ShowNotifications = true,
            Language = "zh-CN",
            EnableStateRestore = true,
            HotkeySettingsWindowSize = new WindowSizeConfig(),
            BrightnessCurveWindowSize = new WindowSizeConfig(),
            MainWindowSize = new WindowSizeConfig(),
            HotkeyEditWindowSize = new WindowSizeConfig(),
            BrightnessCurves = new List<BrightnessCurve> { BrightnessCurve.CreateDefault() },
            BrightnessUpdateIntervalMinutes = DefaultBrightnessUpdateIntervalMinutes,
            BrightnessRuntime = new BrightnessRuntimeConfig(),
            BrightnessCapabilityCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        };
        config.EnsureDefaults();
        return config;
    }
}

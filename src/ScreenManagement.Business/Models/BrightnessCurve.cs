using System.Text.Json.Serialization;

namespace ScreenManagement.Business.Models;

/// <summary>亮度曲线上的单个控制点（一天 24 小时中的某个时刻与目标亮度）</summary>
public class BrightnessCurvePoint
{
    /// <summary>距离当日 00:00 的分钟数（0–1439）</summary>
    public int MinutesOfDay { get; set; }

    /// <summary>目标亮度百分比（0–100）</summary>
    public int Brightness { get; set; }

    /// <summary>格式化的时间文本（HH:mm）</summary>
    [JsonIgnore]
    public string TimeDisplay => $"{Math.Clamp(MinutesOfDay, 0, 1439) / 60:D2}:{Math.Clamp(MinutesOfDay, 0, 1439) % 60:D2}";

    public BrightnessCurvePoint Clone() => new()
    {
        MinutesOfDay = MinutesOfDay,
        Brightness = Brightness
    };
}

/// <summary>24 小时节律亮度曲线预设</summary>
public class BrightnessCurve
{
    /// <summary>内置默认节律曲线的固定标识</summary>
    public const string DefaultCurveId = "default-circadian";

    /// <summary>内置默认节律曲线的默认名称</summary>
    public const string DefaultCurveName = "默认节律曲线";

    /// <summary>曲线唯一标识</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>曲线名称</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>是否为内置默认曲线（可编辑与重置，不可删除）</summary>
    public bool IsBuiltIn { get; set; }

    /// <summary>24 小时控制点集合（至少 2 个点）</summary>
    public List<BrightnessCurvePoint> Points { get; set; } = new();

    /// <summary>创建内置默认日夜节律曲线</summary>
    public static BrightnessCurve CreateDefault() => new()
    {
        Id = DefaultCurveId,
        Name = DefaultCurveName,
        IsBuiltIn = true,
        Points = CreateDefaultPoints()
    };

    /// <summary>创建内置默认节律控制点</summary>
    public static List<BrightnessCurvePoint> CreateDefaultPoints() => new()
    {
        new() { MinutesOfDay = 0 * 60, Brightness = 20 },   // 00:00 → 20%
        new() { MinutesOfDay = 6 * 60, Brightness = 25 },   // 06:00 → 25%
        new() { MinutesOfDay = 8 * 60, Brightness = 60 },   // 08:00 → 60%
        new() { MinutesOfDay = 12 * 60, Brightness = 85 },  // 12:00 → 85%
        new() { MinutesOfDay = 17 * 60, Brightness = 75 },  // 17:00 → 75%
        new() { MinutesOfDay = 20 * 60, Brightness = 45 },  // 20:00 → 45%
        new() { MinutesOfDay = 22 * 60, Brightness = 25 }   // 22:00 → 25%
    };

    /// <summary>规范化控制点：钳制范围、同时间点去重、升序排列</summary>
    public List<BrightnessCurvePoint> GetNormalizedPoints()
    {
        if (Points == null || Points.Count == 0)
            return CreateDefaultPoints();

        var dedup = new Dictionary<int, int>();
        foreach (var pt in Points)
        {
            int mins = Math.Clamp(pt.MinutesOfDay, 0, 1439);
            int val = Math.Clamp(pt.Brightness, 0, 100);
            dedup[mins] = val;
        }

        return dedup
            .OrderBy(kv => kv.Key)
            .Select(kv => new BrightnessCurvePoint { MinutesOfDay = kv.Key, Brightness = kv.Value })
            .ToList();
    }

    public BrightnessCurve Clone() => new()
    {
        Id = Id,
        Name = Name,
        IsBuiltIn = IsBuiltIn,
        Points = Points.Select(p => p.Clone()).ToList()
    };
}

/// <summary>单台显示器的亮度运行态分配类型</summary>
public enum DisplayBrightnessAssignmentMode
{
    /// <summary>手动/固定亮度（脱离全屏动态曲线）</summary>
    Manual = 0,

    /// <summary>绑定指定亮度曲线</summary>
    Curve = 1
}

/// <summary>单台显示器的亮度运行态记录</summary>
public class DisplayBrightnessAssignment
{
    /// <summary>分配模式</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DisplayBrightnessAssignmentMode Mode { get; set; }

    /// <summary>绑定的曲线 ID（Mode == Curve 时有效）</summary>
    public string? CurveId { get; set; }

    public DisplayBrightnessAssignment Clone() => new()
    {
        Mode = Mode,
        CurveId = CurveId
    };
}

/// <summary>持久化的亮度运行态配置（用于重启/开机自启后自动恢复节律调度）</summary>
public class BrightnessRuntimeConfig
{
    /// <summary>
    /// 动态全屏亮度曲线 ID：非空时，所有未在 DisplayAssignments 中单独覆盖的支持亮度显示器均自动跟随此曲线
    /// </summary>
    public string? AllDisplaysCurveId { get; set; }

    /// <summary>按 DeviceId 记录的单台显示器显式亮度绑定/覆盖状态</summary>
    public Dictionary<string, DisplayBrightnessAssignment> DisplayAssignments { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>获取指定显示器当前实际生效的曲线 ID（无则返回 null）</summary>
    public string? GetEffectiveCurveId(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return null;

        if (DisplayAssignments.TryGetValue(deviceId, out var assignment))
        {
            return assignment.Mode == DisplayBrightnessAssignmentMode.Curve
                ? assignment.CurveId
                : null;
        }

        return AllDisplaysCurveId;
    }

    public BrightnessRuntimeConfig Clone()
    {
        var copy = new BrightnessRuntimeConfig
        {
            AllDisplaysCurveId = AllDisplaysCurveId,
            DisplayAssignments = new Dictionary<string, DisplayBrightnessAssignment>(StringComparer.OrdinalIgnoreCase)
        };
        foreach (var kv in DisplayAssignments)
            copy.DisplayAssignments[kv.Key] = kv.Value.Clone();
        return copy;
    }
}

using ScreenManagement.Business.Models;

namespace ScreenManagement.Business.Interfaces;

/// <summary>单台显示器的亮度状态恢复快照</summary>
public sealed class DisplayBrightnessRestoreEntry
{
    public string DeviceId { get; init; } = string.Empty;
    public string? PreviousCurveId { get; init; }
    public int? PreviousBrightness { get; init; }
    public DisplayBrightnessAssignment? PreviousExplicitAssignment { get; init; }
}

/// <summary>供状态恢复（EnableStateRestore）使用的亮度完整快照</summary>
public sealed class BrightnessRestoreSnapshot
{
    public bool WasApplyToAll { get; init; }
    public string? PreviousAllDisplaysCurveId { get; init; }
    public Dictionary<string, DisplayBrightnessAssignment> PreviousAssignments { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);
    public List<DisplayBrightnessRestoreEntry> TargetDisplayEntries { get; init; } = new();
}

/// <summary>
/// 24 小时亮度曲线后台节律调度与运行态管理服务。
/// 负责：对齐整点时钟刻度定时评估、单屏/全屏运行态持久化、休眠唤醒与热插拔/HDR 重同步、状态恢复支持。
/// </summary>
public interface IBrightnessSchedulerService : IDisposable
{
    /// <summary>启动后台节律调度（加载持久化状态并立即同步一次）</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>停止后台节律调度</summary>
    void Stop();

    /// <summary>将指定显示器（或全部支持亮度的显示器）设置为固定亮度，并解除这些显示器的曲线绑定</summary>
    Task ApplyFixedBrightnessAsync(
        IReadOnlyList<string>? targetDisplayIds,
        bool applyToAll,
        int brightness,
        bool refreshHardwareFirst = false);

    /// <summary>为指定显示器（或全部支持亮度的显示器）绑定并立即应用亮度曲线</summary>
    Task ApplyCurveAsync(
        IReadOnlyList<string>? targetDisplayIds,
        bool applyToAll,
        string curveId,
        bool refreshHardwareFirst = false);

    /// <summary>主界面手动拖动单台显示器滑块：立即设置亮度并解除该屏的曲线绑定</summary>
    Task<bool> SetManualBrightnessAsync(string deviceId, int brightness);

    /// <summary>主界面单台显示器快捷切换曲线（curveId 为 null 表示停止曲线转为手动）</summary>
    Task SetDisplayCurveAsync(string deviceId, string? curveId);

    /// <summary>获取指定显示器当前生效的亮度曲线 ID（无则返回 null）</summary>
    string? GetEffectiveCurveId(string deviceId);

    /// <summary>获取当前动态全屏曲线 ID（无则返回 null）</summary>
    string? GetAllDisplaysCurveId();

    /// <summary>检查某显示器是否处于全局动态曲线下且未有单屏偏离</summary>
    bool HasNonMatchingDisplayOverrides(string expectedAllDisplaysCurveId);

    /// <summary>为指定动作采集切换前的亮度快照，用于 EnableStateRestore 状态恢复</summary>
    Task<BrightnessRestoreSnapshot> CaptureSnapshotAsync(IReadOnlyList<string>? targetDisplayIds, bool applyToAll);

    /// <summary>将显示器恢复到先前采集的亮度/曲线快照</summary>
    Task RestoreSnapshotAsync(BrightnessRestoreSnapshot snapshot, bool refreshHardwareFirst = false);

    /// <summary>配置变更（如曲线编辑、周期更改）后重新加载并立即同步运行中的曲线</summary>
    Task OnConfigUpdatedAsync();

    /// <summary>立即评估并同步所有绑定了曲线的活动显示器</summary>
    Task SyncCurvesNowAsync(bool forceRefreshHardware = false, bool forceApply = true);

    /// <summary>响应系统从睡眠/休眠唤醒：延迟等待显示器稳定后刷新通道并重同步</summary>
    void NotifySystemPowerResume();

    /// <summary>响应显示环境变化（热插拔/显示模式切换/HDR 切换）：防抖刷新通道并重同步</summary>
    void NotifyDisplayEnvironmentChanged();

    /// <summary>当亮度运行态或曲线下发完成后触发，通知 UI 刷新</summary>
    event EventHandler? BrightnessStateChanged;
}

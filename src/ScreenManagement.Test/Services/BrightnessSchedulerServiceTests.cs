using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Services;
using Xunit;

namespace ScreenManagement.Test.Services;

public class BrightnessSchedulerServiceTests
{
    private sealed class FixedTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;
        public FixedTimeProvider(DateTime localTime) =>
            _now = new DateTimeOffset(localTime, TimeZoneInfo.Local.GetUtcOffset(localTime));

        public void SetLocalTime(DateTime localTime) =>
            _now = new DateTimeOffset(localTime, TimeZoneInfo.Local.GetUtcOffset(localTime));

        public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Local;
    }

    private readonly Mock<IBrightnessService> _mockBrightness;
    private readonly Mock<IMonitorEnumerationService> _mockMonitors;
    private readonly Mock<IConfigService> _mockConfig;
    private readonly Mock<IDisplayService> _mockDisplay;
    private readonly Mock<IHdrService> _mockHdr;
    private readonly Mock<ILogger<BrightnessSchedulerService>> _mockLogger;
    private readonly FixedTimeProvider _timeProvider;
    private AppConfig _storedConfig;
    private List<DisplayInfo> _displays;

    public BrightnessSchedulerServiceTests()
    {
        _mockBrightness = new Mock<IBrightnessService>();
        _mockMonitors = new Mock<IMonitorEnumerationService>();
        _mockConfig = new Mock<IConfigService>();
        _mockDisplay = new Mock<IDisplayService>();
        _mockHdr = new Mock<IHdrService>();
        _mockLogger = new Mock<ILogger<BrightnessSchedulerService>>();
        _timeProvider = new FixedTimeProvider(new DateTime(2026, 12, 28, 12, 0, 0));

        _storedConfig = AppConfig.CreateDefault();
        _displays = new List<DisplayInfo>
        {
            new() { DeviceId = "disp-A", DisplayName = "Monitor A", IsActive = true, SupportsBrightness = true, CurrentBrightness = 50 },
            new() { DeviceId = "disp-B", DisplayName = "Monitor B", IsActive = true, SupportsBrightness = true, CurrentBrightness = 50 },
            new() { DeviceId = "disp-NO", DisplayName = "NoDDC Monitor", IsActive = true, SupportsBrightness = false }
        };

        _mockConfig.Setup(c => c.LoadAsync()).ReturnsAsync(() => _storedConfig);
        _mockConfig.Setup(c => c.SaveAsync(It.IsAny<AppConfig>()))
            .Callback<AppConfig>(cfg => _storedConfig = cfg)
            .Returns(Task.CompletedTask);

        _mockMonitors.Setup(m => m.GetDisplaysAsync()).ReturnsAsync(() => _displays);
        _mockMonitors.Setup(m => m.RefreshAsync()).Returns(Task.CompletedTask);

        _mockBrightness.Setup(b => b.GetCapability(It.IsAny<string>()))
            .Returns<string>(id =>
            {
                var d = _displays.FirstOrDefault(x => x.DeviceId == id);
                return d != null && d.SupportsBrightness
                    ? new BrightnessCapability(true, BrightnessControlMethod.DdcCi, d.CurrentBrightness)
                    : BrightnessCapability.Unsupported("Not supported");
            });

        _mockBrightness.Setup(b => b.SetBrightnessAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync<string, int, IBrightnessService, bool>((id, val) =>
            {
                var d = _displays.FirstOrDefault(x => x.DeviceId == id);
                if (d == null || !d.SupportsBrightness) return false;
                d.CurrentBrightness = val;
                return true;
            });
    }

    private BrightnessSchedulerService CreateService() => new(
        _mockBrightness.Object,
        _mockMonitors.Object,
        _mockConfig.Object,
        _mockDisplay.Object,
        _mockHdr.Object,
        _mockLogger.Object,
        _timeProvider);

    [Theory]
    [InlineData(10, 0, 0, 15, 15 * 60)]       // 10:00:00 → 10:15:00
    [InlineData(10, 7, 20, 15, 7 * 60 + 40)]  // 10:07:20 → 10:15:00
    [InlineData(23, 50, 0, 15, 10 * 60)]      // 23:50:00 → 次日 00:00:00
    [InlineData(14, 12, 30, 1, 30)]           // 14:12:30 (1m) → 14:13:00
    [InlineData(14, 12, 0, 60, 48 * 60)]      // 14:12:00 (60m) → 15:00:00
    public void ComputeDelayToNextAlignedTick_AlignsToClockBoundaries(
        int h, int m, int s, int interval, int expectedSeconds)
    {
        var now = new DateTime(2026, 12, 28, h, m, s);
        var delay = BrightnessSchedulerService.ComputeDelayToNextAlignedTick(now, interval);

        delay.TotalSeconds.Should().BeApproximately(expectedSeconds, 0.5);
    }

    [Fact]
    public async Task ApplyCurve_MultipleDisplays_AppliesToSupportedAndSkipsUnsupported()
    {
        using var scheduler = CreateService();

        // 12:00 默认曲线目标亮度为 85%
        await scheduler.ApplyCurveAsync(["disp-A", "disp-B", "disp-NO"], applyToAll: false, BrightnessCurve.DefaultCurveId);

        _mockBrightness.Verify(b => b.SetBrightnessAsync("disp-A", 85), Times.Once);
        _mockBrightness.Verify(b => b.SetBrightnessAsync("disp-B", 85), Times.Once);
        _mockBrightness.Verify(b => b.SetBrightnessAsync("disp-NO", It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task ApplyCurve_AllDisplays_NewMonitorAutoJoins_AndManualSliderDetachesOnlyThatMonitor()
    {
        using var scheduler = CreateService();

        // 启用全屏动态默认曲线（12:00 → 85%）
        await scheduler.ApplyCurveAsync(null, applyToAll: true, BrightnessCurve.DefaultCurveId);
        scheduler.GetEffectiveCurveId("disp-A").Should().Be(BrightnessCurve.DefaultCurveId);
        scheduler.GetEffectiveCurveId("disp-B").Should().Be(BrightnessCurve.DefaultCurveId);

        // 手动拖动 disp-B 滑块到 40% → 仅解除 disp-B 的曲线绑定
        await scheduler.SetManualBrightnessAsync("disp-B", 40);
        scheduler.GetEffectiveCurveId("disp-B").Should().BeNull();
        scheduler.GetEffectiveCurveId("disp-A").Should().Be(BrightnessCurve.DefaultCurveId);

        // 新接入第三台支持亮度的显示器 disp-C
        _displays.Add(new DisplayInfo
        {
            DeviceId = "disp-C",
            DisplayName = "Monitor C",
            IsActive = true,
            SupportsBrightness = true,
            CurrentBrightness = 50
        });

        // 时间推进到 20:00（默认曲线目标 45%）
        _timeProvider.SetLocalTime(new DateTime(2026, 12, 28, 20, 0, 0));
        await scheduler.SyncCurvesNowAsync(forceRefreshHardware: false, forceApply: false);

        // A 和新接入的 C 更新到 45%，手动脱离的 B 保持 40% 不被覆盖
        _displays.First(d => d.DeviceId == "disp-A").CurrentBrightness.Should().Be(45);
        _displays.First(d => d.DeviceId == "disp-C").CurrentBrightness.Should().Be(45);
        _displays.First(d => d.DeviceId == "disp-B").CurrentBrightness.Should().Be(40);
    }

    [Fact]
    public async Task SyncCurvesNow_NonForced_SkipsHardwareWriteWhenTargetUnchanged()
    {
        using var scheduler = CreateService();

        await scheduler.ApplyCurveAsync(["disp-A"], applyToAll: false, BrightnessCurve.DefaultCurveId);
        _mockBrightness.Verify(b => b.SetBrightnessAsync("disp-A", 85), Times.Once);

        // 同一时刻常规周期检查：目标亮度仍是 85%，不应再次写入硬件
        await scheduler.SyncCurvesNowAsync(forceRefreshHardware: false, forceApply: false);
        _mockBrightness.Verify(b => b.SetBrightnessAsync("disp-A", It.IsAny<int>()), Times.Once);

        // 时间变化到 22:00（目标 25%）→ 触发一次新写入
        _timeProvider.SetLocalTime(new DateTime(2026, 12, 28, 22, 0, 0));
        await scheduler.SyncCurvesNowAsync(forceRefreshHardware: false, forceApply: false);
        _mockBrightness.Verify(b => b.SetBrightnessAsync("disp-A", 25), Times.Once);
    }

    [Fact]
    public void AppConfig_EnsureDefaults_ClampsIntervalAndRestoresDefaultCurve()
    {
        var legacy = new AppConfig
        {
            BrightnessCurves = new List<BrightnessCurve>(),
            BrightnessUpdateIntervalMinutes = 120
        };

        legacy.EnsureDefaults();

        legacy.BrightnessUpdateIntervalMinutes.Should().Be(60);
        legacy.BrightnessCurves.Should().ContainSingle(c => c.Id == BrightnessCurve.DefaultCurveId && c.IsBuiltIn);

        var zeroInterval = new AppConfig { BrightnessUpdateIntervalMinutes = 0 };
        zeroInterval.EnsureDefaults();
        zeroInterval.BrightnessUpdateIntervalMinutes.Should().Be(15);
    }
}

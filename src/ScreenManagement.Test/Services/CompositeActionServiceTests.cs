using Microsoft.Extensions.Logging;
using Moq;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Services;
using Xunit;
using FluentAssertions;

namespace ScreenManagement.Test.Services;

public class CompositeActionServiceTests
{
    private readonly Mock<IDisplayService> _mockDisplayService;
    private readonly Mock<IHdrService> _mockHdrService;
    private readonly Mock<IConfigService> _mockConfigService;
    private readonly Mock<ILogger<CompositeActionService>> _mockLogger;
    private readonly CompositeActionService _service;

    public CompositeActionServiceTests()
    {
        _mockDisplayService = new Mock<IDisplayService>();
        _mockHdrService = new Mock<IHdrService>();
        _mockConfigService = new Mock<IConfigService>();
        _mockLogger = new Mock<ILogger<CompositeActionService>>();

        _mockDisplayService
            .Setup(s => s.SetDisplayModeAsync(It.IsAny<DisplayMode>()))
            .ReturnsAsync(true);
        _mockDisplayService
            .Setup(s => s.GetCurrentMode())
            .Returns(DisplayMode.Internal);

        _mockHdrService
            .Setup(s => s.ToggleHdrAsync(It.IsAny<string>()))
            .ReturnsAsync(true);

        _mockConfigService
            .Setup(s => s.LoadAsync())
            .ReturnsAsync(new AppConfig { EnableStateRestore = false });

        _service = new CompositeActionService(
            _mockDisplayService.Object,
            _mockHdrService.Object,
            _mockConfigService.Object,
            _mockLogger.Object);
    }

    [Fact]
    public async Task Execute_SetDisplayMode_CallsDisplayService()
    {
        // Arrange
        var binding = new HotkeyBinding
        {
            ActionType = HotkeyActionType.SetDisplayMode,
            TargetMode = DisplayMode.Extend
        };

        // Act
        await _service.ExecuteAsync(binding);

        // Assert
        _mockDisplayService.Verify(
            s => s.SetDisplayModeAsync(DisplayMode.Extend),
            Times.Once);
    }

    [Fact]
    public async Task Execute_ToggleHdr_CallsHdrService()
    {
        // Arrange
        var binding = new HotkeyBinding
        {
            ActionType = HotkeyActionType.ToggleHdr,
            TargetDisplayId = "test:0"
        };

        // Act
        await _service.ExecuteAsync(binding);

        // Assert
        _mockHdrService.Verify(
            s => s.ToggleHdrAsync("test:0"),
            Times.Once);
    }

    [Fact]
    public async Task Execute_CompositeAction_ExecutesSubActions()
    {
        // Arrange
        var binding = new HotkeyBinding
        {
            ActionType = HotkeyActionType.CompositeAction,
            SubActions = new List<HotkeyBinding>
            {
                new() { ActionType = HotkeyActionType.SetDisplayMode, TargetMode = DisplayMode.Extend },
                new() { ActionType = HotkeyActionType.ToggleHdr, TargetDisplayId = "display:0" }
            }
        };

        // Act
        await _service.ExecuteAsync(binding);

        // Assert
        _mockDisplayService.Verify(
            s => s.SetDisplayModeAsync(DisplayMode.Extend),
            Times.Once);
        _mockHdrService.Verify(
            s => s.ToggleHdrAsync("display:0"),
            Times.Once);
    }

    [Fact]
    public async Task Execute_CompositeWithNoSubActions_DoesNotThrow()
    {
        // Arrange
        var binding = new HotkeyBinding
        {
            ActionType = HotkeyActionType.CompositeAction,
            SubActions = new List<HotkeyBinding>()
        };

        // Act
        var act = () => _service.ExecuteAsync(binding);

        // Assert
        await act.Should().NotThrowAsync();
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Bug fix 1: 状态恢复——已处于目标状态但无历史时不应触发无意义切换
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task StateRestore_SetDisplayMode_AlreadyAtTargetNoHistory_DoesNotSwitch()
    {
        // 已处于目标状态且没有历史记录 → 不应调用 SetDisplayModeAsync
        _mockConfigService
            .Setup(s => s.LoadAsync())
            .ReturnsAsync(new AppConfig { EnableStateRestore = true });
        _mockDisplayService
            .Setup(s => s.GetCurrentMode())
            .Returns(DisplayMode.Extend); // 当前已是目标

        var binding = new HotkeyBinding
        {
            ActionType = HotkeyActionType.SetDisplayMode,
            TargetMode = DisplayMode.Extend
        };

        await _service.ExecuteAsync(binding);

        _mockDisplayService.Verify(
            s => s.SetDisplayModeAsync(It.IsAny<DisplayMode>()),
            Times.Never);
    }

    [Fact]
    public async Task StateRestore_SetDisplayMode_SwitchThenRestore()
    {
        // 第一次按键：不在目标 → 切换；第二次按键：已在目标且有历史 → 恢复
        _mockConfigService
            .Setup(s => s.LoadAsync())
            .ReturnsAsync(new AppConfig { EnableStateRestore = true });

        var currentMode = DisplayMode.Internal;
        _mockDisplayService
            .Setup(s => s.GetCurrentMode())
            .Returns(() => currentMode);
        _mockDisplayService
            .Setup(s => s.SetDisplayModeAsync(It.IsAny<DisplayMode>()))
            .Callback<DisplayMode>(m => currentMode = m)
            .ReturnsAsync(true);

        var binding = new HotkeyBinding
        {
            ActionType = HotkeyActionType.SetDisplayMode,
            TargetMode = DisplayMode.Extend
        };

        // 第一次：Internal → Extend
        await _service.ExecuteAsync(binding);
        currentMode.Should().Be(DisplayMode.Extend);

        // 第二次：Extend（目标）→ 恢复到 Internal
        await _service.ExecuteAsync(binding);
        currentMode.Should().Be(DisplayMode.Internal);

        // 第三次：不在目标（Internal）→ 再次切换到 Extend
        await _service.ExecuteAsync(binding);
        currentMode.Should().Be(DisplayMode.Extend);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Bug fix 2: 组合动作——整体预判模式，避免子动作互相影响状态检测
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task StateRestore_CompositeAction_CapturesAllStateBeforeApply()
    {
        // 验证：应用组合动作时，所有子动作的历史状态在任何切换发生前就被采集
        // 场景：[SetDisplayMode(External), SetHDR(DisplayX, true)]
        // 第一次按键时 DisplayMode=Extend、HDR=false → 应保存 Extend 和 false
        _mockConfigService
            .Setup(s => s.LoadAsync())
            .ReturnsAsync(new AppConfig { EnableStateRestore = true });

        var currentDisplayMode = DisplayMode.Extend;
        var currentHdr = false;

        _mockDisplayService
            .Setup(s => s.GetCurrentMode())
            .Returns(() => currentDisplayMode);
        _mockDisplayService
            .Setup(s => s.SetDisplayModeAsync(It.IsAny<DisplayMode>()))
            .Callback<DisplayMode>(m => currentDisplayMode = m)
            .ReturnsAsync(true);

        _mockHdrService
            .Setup(s => s.IsHdrEnabledAsync(It.IsAny<string>()))
            .ReturnsAsync(() => currentHdr);
        _mockHdrService
            .Setup(s => s.SetHdrAsync(It.IsAny<string>(), It.IsAny<bool>()))
            .Callback<string, bool>((_, v) => currentHdr = v)
            .ReturnsAsync(true);

        var displaySubAction = new HotkeyBinding
        {
            Id = "sub-display",
            ActionType = HotkeyActionType.SetDisplayMode,
            TargetMode = DisplayMode.External
        };
        var hdrSubAction = new HotkeyBinding
        {
            Id = "sub-hdr",
            ActionType = HotkeyActionType.ToggleHdr,
            TargetDisplayId = "display:0",
            HdrTargetState = true
        };
        var composite = new HotkeyBinding
        {
            ActionType = HotkeyActionType.CompositeAction,
            SubActions = new List<HotkeyBinding> { displaySubAction, hdrSubAction }
        };

        // 第一次：应用 → External + HDR on
        await _service.ExecuteAsync(composite);
        currentDisplayMode.Should().Be(DisplayMode.External);
        currentHdr.Should().BeTrue();

        // 第二次：应恢复到 Extend + HDR off
        await _service.ExecuteAsync(composite);
        currentDisplayMode.Should().Be(DisplayMode.Extend);
        currentHdr.Should().BeFalse();
    }

    [Fact]
    public async Task StateRestore_CompositeAction_RestoreUsesStoredState_NotCurrentState()
    {
        // 关键验证：恢复时直接读取已存储的历史值，不重新检测当前状态
        // 模拟切换显示模式后 HDR 状态被系统重置的场景
        _mockConfigService
            .Setup(s => s.LoadAsync())
            .ReturnsAsync(new AppConfig { EnableStateRestore = true });

        var callOrder = new List<string>();
        var currentDisplayMode = DisplayMode.Extend;

        _mockDisplayService
            .Setup(s => s.GetCurrentMode())
            .Returns(() => currentDisplayMode);
        _mockDisplayService
            .Setup(s => s.SetDisplayModeAsync(It.IsAny<DisplayMode>()))
            .Callback<DisplayMode>(m =>
            {
                currentDisplayMode = m;
                callOrder.Add($"SetDisplay:{m}");
            })
            .ReturnsAsync(true);

        // HDR 状态随显示模式切换而重置（模拟系统行为）
        var hdrState = false;
        _mockHdrService
            .Setup(s => s.IsHdrEnabledAsync(It.IsAny<string>()))
            .ReturnsAsync(() => hdrState);
        _mockHdrService
            .Setup(s => s.SetHdrAsync(It.IsAny<string>(), It.IsAny<bool>()))
            .Callback<string, bool>((_, v) =>
            {
                hdrState = v;
                callOrder.Add($"SetHdr:{v}");
            })
            .ReturnsAsync(true);

        var displaySubAction = new HotkeyBinding
        {
            Id = "sub-display",
            ActionType = HotkeyActionType.SetDisplayMode,
            TargetMode = DisplayMode.External
        };
        var hdrSubAction = new HotkeyBinding
        {
            Id = "sub-hdr",
            ActionType = HotkeyActionType.ToggleHdr,
            TargetDisplayId = "display:0",
            HdrTargetState = true
        };
        var composite = new HotkeyBinding
        {
            ActionType = HotkeyActionType.CompositeAction,
            SubActions = new List<HotkeyBinding> { displaySubAction, hdrSubAction }
        };

        // 第一次：应用
        await _service.ExecuteAsync(composite);
        callOrder.Should().ContainInOrder("SetDisplay:External", "SetHdr:True");

        callOrder.Clear();

        // 第二次：恢复（不管 HDR 现在的实际状态如何，都应恢复到历史值 false）
        await _service.ExecuteAsync(composite);
        callOrder.Should().ContainInOrder("SetDisplay:Extend", "SetHdr:False");
        currentDisplayMode.Should().Be(DisplayMode.Extend);
        hdrState.Should().BeFalse();
    }

    // ──────────────────────────────────────────────────────────────────────────
    // 亮度动作与组合动作状态恢复测试
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task StateRestore_SetBrightnessFixed_ToleranceWithinOnePercent_TriggersRestore()
    {
        var config = AppConfig.CreateDefault();
        config.EnableStateRestore = true;

        var mockScheduler = new Mock<IBrightnessSchedulerService>();
        var mockBrightness = new Mock<IBrightnessService>();
        var mockMonitors = new Mock<IMonitorEnumerationService>();

        var displays = new List<DisplayInfo>
        {
            new() { DeviceId = "disp-1", DisplayName = "Monitor 1", IsActive = true, SupportsBrightness = true, CurrentBrightness = 80 }
        };
        int hwBrightness = 80;
        string? activeCurve = BrightnessCurve.DefaultCurveId;

        _mockConfigService.Setup(c => c.LoadAsync()).ReturnsAsync(config);
        mockMonitors.Setup(m => m.GetDisplaysAsync()).ReturnsAsync(displays);
        mockBrightness.Setup(b => b.GetCapability("disp-1"))
            .Returns(() => new BrightnessCapability(true, BrightnessControlMethod.Wmi, hwBrightness));
        mockBrightness.Setup(b => b.GetBrightnessAsync("disp-1"))
            .ReturnsAsync(() => hwBrightness);

        mockScheduler.Setup(s => s.GetEffectiveCurveId("disp-1")).Returns(() => activeCurve);
        mockScheduler.Setup(s => s.CaptureSnapshotAsync(It.IsAny<IReadOnlyList<string>?>(), false))
            .ReturnsAsync(() => new BrightnessRestoreSnapshot
            {
                WasApplyToAll = false,
                TargetDisplayEntries =
                [
                    new DisplayBrightnessRestoreEntry
                    {
                        DeviceId = "disp-1",
                        PreviousCurveId = activeCurve,
                        PreviousBrightness = hwBrightness
                    }
                ]
            });

        // 模拟 WMI 离散档位：请求 60%，硬件实际落在 59%（在 ±1% 容差内）
        mockScheduler.Setup(s => s.ApplyFixedBrightnessAsync(It.IsAny<IReadOnlyList<string>?>(), false, 60, false))
            .Callback(() =>
            {
                activeCurve = null;
                hwBrightness = 59;
            })
            .Returns(Task.CompletedTask);

        mockScheduler.Setup(s => s.RestoreSnapshotAsync(It.IsAny<BrightnessRestoreSnapshot>(), false))
            .Callback<BrightnessRestoreSnapshot, bool>((snap, _) =>
            {
                activeCurve = snap.TargetDisplayEntries[0].PreviousCurveId;
                hwBrightness = snap.TargetDisplayEntries[0].PreviousBrightness ?? 80;
            })
            .Returns(Task.CompletedTask);

        var service = new CompositeActionService(
            _mockDisplayService.Object,
            _mockHdrService.Object,
            _mockConfigService.Object,
            _mockLogger.Object,
            mockScheduler.Object,
            mockBrightness.Object,
            mockMonitors.Object,
            new TestTimeProvider());

        var binding = new HotkeyBinding
        {
            Id = "bri-fixed",
            ActionType = HotkeyActionType.SetBrightness,
            BrightnessMode = BrightnessMode.Fixed,
            TargetBrightness = 60,
            TargetDisplayIds = ["disp-1"]
        };

        // 第一次：应用固定 60%（硬件实落 59%）
        await service.ExecuteAsync(binding);
        hwBrightness.Should().Be(59);
        activeCurve.Should().BeNull();

        // 第二次：59% 在 60%±1% 容差内 → 应触发状态恢复，还原回原曲线与 80%
        await service.ExecuteAsync(binding);
        activeCurve.Should().Be(BrightnessCurve.DefaultCurveId);
        hwBrightness.Should().Be(80);
    }

    [Fact]
    public async Task StateRestore_CompositeDisplayHdrAndBrightness_RefreshesChannelAndRestoresAll()
    {
        var config = AppConfig.CreateDefault();
        config.EnableStateRestore = true;

        var mockScheduler = new Mock<IBrightnessSchedulerService>();
        var mockBrightness = new Mock<IBrightnessService>();
        var mockMonitors = new Mock<IMonitorEnumerationService>();

        var currentMode = DisplayMode.Extend;
        bool currentHdr = false;
        int currentBri = 85;
        string? currentCurve = BrightnessCurve.DefaultCurveId;

        var displays = new List<DisplayInfo>
        {
            new() { DeviceId = "disp-1", DisplayName = "OLED", IsActive = true, SupportsBrightness = true, CurrentBrightness = 85 },
            new() { DeviceId = "disp-unsupported", DisplayName = "OldVGA", IsActive = true, SupportsBrightness = false }
        };

        _mockConfigService.Setup(c => c.LoadAsync()).ReturnsAsync(config);
        _mockDisplayService.Setup(d => d.GetCurrentMode()).Returns(() => currentMode);
        _mockDisplayService.Setup(d => d.SetDisplayModeAsync(It.IsAny<DisplayMode>()))
            .Callback<DisplayMode>(m => currentMode = m)
            .ReturnsAsync(true);
        _mockHdrService.Setup(h => h.IsHdrEnabledAsync("disp-1")).ReturnsAsync(() => currentHdr);
        _mockHdrService.Setup(h => h.SetHdrAsync("disp-1", It.IsAny<bool>()))
            .Callback<string, bool>((_, v) => currentHdr = v)
            .ReturnsAsync(true);

        mockMonitors.Setup(m => m.GetDisplaysAsync()).ReturnsAsync(displays);
        mockMonitors.Setup(m => m.RefreshAsync()).Returns(Task.CompletedTask);
        mockBrightness.Setup(b => b.GetCapability("disp-1"))
            .Returns(() => new BrightnessCapability(true, BrightnessControlMethod.HdrSdrWhiteLevel, currentBri));
        mockBrightness.Setup(b => b.GetCapability("disp-unsupported"))
            .Returns(BrightnessCapability.Unsupported("No DDC"));
        mockBrightness.Setup(b => b.GetBrightnessAsync("disp-1")).ReturnsAsync(() => currentBri);

        mockScheduler.Setup(s => s.GetEffectiveCurveId("disp-1")).Returns(() => currentCurve);
        mockScheduler.Setup(s => s.CaptureSnapshotAsync(It.IsAny<IReadOnlyList<string>?>(), false))
            .ReturnsAsync(() => new BrightnessRestoreSnapshot
            {
                WasApplyToAll = false,
                TargetDisplayEntries =
                [
                    new DisplayBrightnessRestoreEntry
                    {
                        DeviceId = "disp-1",
                        PreviousCurveId = currentCurve,
                        PreviousBrightness = currentBri
                    }
                ]
            });
        mockScheduler.Setup(s => s.ApplyFixedBrightnessAsync(It.IsAny<IReadOnlyList<string>?>(), false, 40, false))
            .Callback(() =>
            {
                currentCurve = null;
                currentBri = 40;
            })
            .Returns(Task.CompletedTask);
        mockScheduler.Setup(s => s.RestoreSnapshotAsync(It.IsAny<BrightnessRestoreSnapshot>(), false))
            .Callback<BrightnessRestoreSnapshot, bool>((snap, _) =>
            {
                currentCurve = snap.TargetDisplayEntries[0].PreviousCurveId;
                currentBri = snap.TargetDisplayEntries[0].PreviousBrightness ?? 85;
            })
            .Returns(Task.CompletedTask);

        var service = new CompositeActionService(
            _mockDisplayService.Object,
            _mockHdrService.Object,
            _mockConfigService.Object,
            _mockLogger.Object,
            mockScheduler.Object,
            mockBrightness.Object,
            mockMonitors.Object,
            new TestTimeProvider());

        var movieMode = new HotkeyBinding
        {
            Id = "movie-mode",
            ActionType = HotkeyActionType.CompositeAction,
            SubActions =
            [
                new HotkeyBinding { Id = "m-disp", ActionType = HotkeyActionType.SetDisplayMode, TargetMode = DisplayMode.External },
                new HotkeyBinding { Id = "m-hdr", ActionType = HotkeyActionType.ToggleHdr, TargetDisplayId = "disp-1", HdrTargetState = true },
                new HotkeyBinding
                {
                    Id = "m-bri",
                    ActionType = HotkeyActionType.SetBrightness,
                    BrightnessMode = BrightnessMode.Fixed,
                    TargetBrightness = 40,
                    TargetDisplayIds = ["disp-1", "disp-unsupported"]
                }
            ]
        };

        // 第一次：切 External + 开 HDR + 刷新通道 + 亮度设为 40%（自动忽略 disp-unsupported）
        await service.ExecuteAsync(movieMode);
        currentMode.Should().Be(DisplayMode.External);
        currentHdr.Should().BeTrue();
        currentBri.Should().Be(40);
        currentCurve.Should().BeNull();
        mockMonitors.Verify(m => m.RefreshAsync(), Times.Once);

        // 第二次：完整恢复为 Extend + 关 HDR + 恢复默认节律曲线与原亮度
        await service.ExecuteAsync(movieMode);
        currentMode.Should().Be(DisplayMode.Extend);
        currentHdr.Should().BeFalse();
        currentCurve.Should().Be(BrightnessCurve.DefaultCurveId);
        currentBri.Should().Be(85);
        mockMonitors.Verify(m => m.RefreshAsync(), Times.Exactly(2));
    }

    // ──────────────────────────────────────────────────────────────────────────
    // 亮度延迟配置测试（默认 5 秒，范围 1–10 秒）
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SetBrightness_DefaultDelay_WaitsFiveSecondsThenRefreshesAndApplies()
    {
        var config = AppConfig.CreateDefault();
        config.EnableStateRestore = false;
        _mockConfigService.Setup(c => c.LoadAsync()).ReturnsAsync(config);

        var mockScheduler = new Mock<IBrightnessSchedulerService>();
        var mockBrightness = new Mock<IBrightnessService>();
        var mockMonitors = new Mock<IMonitorEnumerationService>();
        mockScheduler.Setup(s => s.ApplyFixedBrightnessAsync(It.IsAny<IReadOnlyList<string>?>(), false, 60, false))
            .Returns(Task.CompletedTask);
        mockMonitors.Setup(m => m.GetDisplaysAsync()).ReturnsAsync(new List<DisplayInfo>
        {
            new() { DeviceId = "disp-1", DisplayName = "Monitor 1", IsActive = true, SupportsBrightness = true }
        });

        var timeProvider = new TestTimeProvider();
        var refreshTimes = new List<DateTimeOffset>();
        mockMonitors.Setup(m => m.RefreshAsync())
            .Callback(() => refreshTimes.Add(timeProvider.GetUtcNow()))
            .Returns(Task.CompletedTask);

        var service = new CompositeActionService(
            _mockDisplayService.Object,
            _mockHdrService.Object,
            _mockConfigService.Object,
            _mockLogger.Object,
            mockScheduler.Object,
            mockBrightness.Object,
            mockMonitors.Object,
            timeProvider);

        var binding = new HotkeyBinding
        {
            Id = "bri-default-delay",
            ActionType = HotkeyActionType.SetBrightness,
            BrightnessMode = BrightnessMode.Fixed,
            TargetBrightness = 60,
            TargetDisplayIds = ["disp-1"]
        };

        await service.ExecuteAsync(binding);

        refreshTimes.Should().ContainSingle();
        refreshTimes[0].Should().Be(timeProvider.StartTime.AddSeconds(5));
        mockScheduler.Verify(
            s => s.ApplyFixedBrightnessAsync(It.IsAny<IReadOnlyList<string>?>(), false, 60, false),
            Times.Once);
    }

    [Fact]
    public async Task Composite_MultipleBrightnessSubActions_UsesConfiguredDelayWithoutCumulativeWait()
    {
        var config = AppConfig.CreateDefault();
        config.EnableStateRestore = false;
        _mockConfigService.Setup(c => c.LoadAsync()).ReturnsAsync(config);

        var mockScheduler = new Mock<IBrightnessSchedulerService>();
        var mockBrightness = new Mock<IBrightnessService>();
        var mockMonitors = new Mock<IMonitorEnumerationService>();
        mockScheduler.Setup(s => s.ApplyFixedBrightnessAsync(It.IsAny<IReadOnlyList<string>?>(), false, It.IsAny<int>(), false))
            .Returns(Task.CompletedTask);
        mockMonitors.Setup(m => m.GetDisplaysAsync()).ReturnsAsync(new List<DisplayInfo>
        {
            new() { DeviceId = "disp-1", DisplayName = "Monitor 1", IsActive = true, SupportsBrightness = true },
            new() { DeviceId = "disp-2", DisplayName = "Monitor 2", IsActive = true, SupportsBrightness = true }
        });

        var timeProvider = new TestTimeProvider();
        var refreshTimes = new List<DateTimeOffset>();
        mockMonitors.Setup(m => m.RefreshAsync())
            .Callback(() => refreshTimes.Add(timeProvider.GetUtcNow()))
            .Returns(Task.CompletedTask);

        var service = new CompositeActionService(
            _mockDisplayService.Object,
            _mockHdrService.Object,
            _mockConfigService.Object,
            _mockLogger.Object,
            mockScheduler.Object,
            mockBrightness.Object,
            mockMonitors.Object,
            timeProvider);

        var composite = new HotkeyBinding
        {
            Id = "standard-mode",
            ActionType = HotkeyActionType.CompositeAction,
            SubActions =
            [
                new HotkeyBinding
                {
                    Id = "b1",
                    ActionType = HotkeyActionType.SetBrightness,
                    BrightnessMode = BrightnessMode.Fixed,
                    TargetBrightness = 70,
                    TargetDisplayIds = ["disp-1"]
                },
                new HotkeyBinding
                {
                    Id = "b2",
                    ActionType = HotkeyActionType.SetBrightness,
                    BrightnessMode = BrightnessMode.Fixed,
                    TargetBrightness = 60,
                    TargetDisplayIds = ["disp-2"],
                    BrightnessDelaySeconds = 5
                }
            ]
        };

        await service.ExecuteAsync(composite);

        refreshTimes.Should().ContainSingle();
        refreshTimes[0].Should().Be(timeProvider.StartTime.AddSeconds(5));
        mockScheduler.Verify(
            s => s.ApplyFixedBrightnessAsync(It.IsAny<IReadOnlyList<string>?>(), false, 70, false),
            Times.Once);
        mockScheduler.Verify(
            s => s.ApplyFixedBrightnessAsync(It.IsAny<IReadOnlyList<string>?>(), false, 60, false),
            Times.Once);
    }

    [Fact]
    public async Task SetBrightness_CustomDelay_WaitsConfiguredSeconds()
    {
        var config = AppConfig.CreateDefault();
        config.EnableStateRestore = false;
        _mockConfigService.Setup(c => c.LoadAsync()).ReturnsAsync(config);

        var mockScheduler = new Mock<IBrightnessSchedulerService>();
        var mockBrightness = new Mock<IBrightnessService>();
        var mockMonitors = new Mock<IMonitorEnumerationService>();
        mockScheduler.Setup(s => s.ApplyFixedBrightnessAsync(It.IsAny<IReadOnlyList<string>?>(), false, 40, false))
            .Returns(Task.CompletedTask);
        mockMonitors.Setup(m => m.GetDisplaysAsync()).ReturnsAsync(new List<DisplayInfo>
        {
            new() { DeviceId = "disp-1", DisplayName = "Monitor 1", IsActive = true, SupportsBrightness = true }
        });

        var timeProvider = new TestTimeProvider();
        DateTimeOffset? refreshedAt = null;
        mockMonitors.Setup(m => m.RefreshAsync())
            .Callback(() => refreshedAt = timeProvider.GetUtcNow())
            .Returns(Task.CompletedTask);

        var service = new CompositeActionService(
            _mockDisplayService.Object,
            _mockHdrService.Object,
            _mockConfigService.Object,
            _mockLogger.Object,
            mockScheduler.Object,
            mockBrightness.Object,
            mockMonitors.Object,
            timeProvider);

        var binding = new HotkeyBinding
        {
            Id = "bri-custom-delay",
            ActionType = HotkeyActionType.SetBrightness,
            BrightnessMode = BrightnessMode.Fixed,
            TargetBrightness = 40,
            TargetDisplayIds = ["disp-1"],
            BrightnessDelaySeconds = 2
        };

        await service.ExecuteAsync(binding);

        refreshedAt.Should().Be(timeProvider.StartTime.AddSeconds(2));
        mockScheduler.Verify(
            s => s.ApplyFixedBrightnessAsync(It.IsAny<IReadOnlyList<string>?>(), false, 40, false),
            Times.Once);
    }
}

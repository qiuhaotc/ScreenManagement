using Microsoft.Extensions.Logging;
using Moq;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Services;
using Xunit;
using FluentAssertions;

namespace ScreenManagement.Test.Services;

public class ConfigServiceTests
{
    private readonly Mock<ILogger<ConfigService>> _mockLogger;
    private readonly ConfigService _service;

    public ConfigServiceTests()
    {
        _mockLogger = new Mock<ILogger<ConfigService>>();
        _service = new ConfigService(_mockLogger.Object);
    }

    [Fact]
    public async Task SaveAndLoad_PreservesData()
    {
        // Arrange
        var original = AppConfig.CreateDefault();
        original.AutoStart = true;
        original.HotkeyBindings.Add(new HotkeyBinding
        {
            ActionType = HotkeyActionType.SetDisplayMode,
            TargetMode = DisplayMode.Extend,
            Modifiers = ModifierKeys.Control | ModifierKeys.Alt,
            Key = 0x42, // B
            IsEnabled = true
        });

        original.HotkeyBindings[0].IsEnabled = false;

        // Act
        await _service.SaveAsync(original);
        var loaded = await _service.LoadAsync();

        // Assert
        loaded.AutoStart.Should().BeTrue();
        loaded.HotkeyBindings[0].IsEnabled.Should().BeFalse();
        loaded.HotkeyBindings.Should().HaveCount(original.HotkeyBindings.Count);
    }

    [Fact]
    public void ConfigFilePath_IsInAppData()
    {
        // Assert
        _service.ConfigFilePath.Should().Contain("ScreenManagement");
        _service.ConfigFilePath.Should().Contain("config.json");
    }

    [Fact]
    public async Task SaveAsync_CreatesDirectory()
    {
        // Arrange
        var config = AppConfig.CreateDefault();

        // Act
        var act = () => _service.SaveAsync(config);

        // Assert
        await act.Should().NotThrowAsync();
        File.Exists(_service.ConfigFilePath).Should().BeTrue();
    }

    [Fact]
    public async Task SaveAndLoad_PreservesBrightnessCurvesRuntimeAndCapabilityCache()
    {
        var original = AppConfig.CreateDefault();
        original.BrightnessUpdateIntervalMinutes = 20;
        original.BrightnessCurves.Add(new BrightnessCurve
        {
            Id = "custom-night",
            Name = "夜间护眼",
            IsBuiltIn = false,
            Points =
            [
                new BrightnessCurvePoint { MinutesOfDay = 0, Brightness = 15 },
                new BrightnessCurvePoint { MinutesOfDay = 720, Brightness = 65 }
            ]
        });
        original.BrightnessRuntime.AllDisplaysCurveId = "custom-night";
        original.BrightnessRuntime.DisplayAssignments[@"\\?\DISPLAY#DEL1234#1"] = new DisplayBrightnessAssignment
        {
            Mode = DisplayBrightnessAssignmentMode.Manual
        };
        original.BrightnessCapabilityCache[@"\\?\DISPLAY#DEL1234#1"] = true;
        original.HotkeyBindings.Add(new HotkeyBinding
        {
            ActionType = HotkeyActionType.SetBrightness,
            BrightnessMode = BrightnessMode.Curve,
            BrightnessCurveId = "custom-night",
            ApplyToAllDisplays = false,
            TargetDisplayIds = [@"\\?\DISPLAY#DEL1234#1"],
            BrightnessDelaySeconds = 3,
            Modifiers = ModifierKeys.Control | ModifierKeys.Alt,
            Key = 0x74
        });

        await _service.SaveAsync(original);
        var loaded = await _service.LoadAsync();

        loaded.BrightnessUpdateIntervalMinutes.Should().Be(20);
        loaded.BrightnessCurves.Should().Contain(c => c.Id == "custom-night" && c.Name == "夜间护眼");
        loaded.BrightnessRuntime.AllDisplaysCurveId.Should().Be("custom-night");
        loaded.BrightnessRuntime.DisplayAssignments.Should().ContainKey(@"\\?\DISPLAY#DEL1234#1");
        loaded.BrightnessCapabilityCache.Should().Contain(@"\\?\DISPLAY#DEL1234#1", true);
        loaded.HotkeyBindings.Should().ContainSingle(b =>
            b.ActionType == HotkeyActionType.SetBrightness &&
            b.BrightnessMode == BrightnessMode.Curve &&
            b.BrightnessCurveId == "custom-night" &&
            b.BrightnessDelaySeconds == 3);
    }

    [Fact]
    public async Task SaveAndLoad_PreservesWindowSizes()
    {
        var original = AppConfig.CreateDefault();
        original.HotkeySettingsWindowSize = new WindowSizeConfig { Width = 720, Height = 560 };
        original.BrightnessCurveWindowSize = new WindowSizeConfig { Width = 1024, Height = 768 };
        original.MainWindowSize = new WindowSizeConfig { Width = 900, Height = 700 };
        original.HotkeyEditWindowSize = new WindowSizeConfig { Width = 600, Height = 720 };

        await _service.SaveAsync(original);
        var loaded = await _service.LoadAsync();

        loaded.HotkeySettingsWindowSize.Should().BeEquivalentTo(new { Width = 720d, Height = 560d });
        loaded.BrightnessCurveWindowSize.Should().BeEquivalentTo(new { Width = 1024d, Height = 768d });
        loaded.MainWindowSize.Should().BeEquivalentTo(new { Width = 900d, Height = 700d });
        loaded.HotkeyEditWindowSize.Should().BeEquivalentTo(new { Width = 600d, Height = 720d });
    }
}

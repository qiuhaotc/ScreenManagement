using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Services;
using ScreenManagement.Business.Services.Brightness;
using Xunit;

namespace ScreenManagement.Test.Services;

public class BrightnessServiceTests
{
    private readonly Mock<IBrightnessBackendProvider> _mockBackend;
    private readonly Mock<ILogger<BrightnessService>> _mockLogger;
    private readonly BrightnessService _service;

    public BrightnessServiceTests()
    {
        _mockBackend = new Mock<IBrightnessBackendProvider>();
        _mockLogger = new Mock<ILogger<BrightnessService>>();
        _service = new BrightnessService(_mockBackend.Object, _mockLogger.Object);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // BrightnessHelper 纯函数测试
    // ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(@"\\?\DISPLAY#DELA1D2#5&1234&0&UID4356#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"DISPLAY\DELA1D2\5&1234&0&UID4356")]
    [InlineData(@"\\?\DISPLAY#AUO21ED#4&1a2b3c&0&UID8388688#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"DISPLAY\AUO21ED\4&1a2b3c&0&UID8388688")]
    [InlineData("", null)]
    [InlineData("invalid-path", null)]
    public void ExtractDeviceInstanceId_ParsesMonitorDevicePathCorrectly(string input, string? expected)
    {
        BrightnessHelper.ExtractDeviceInstanceId(input).Should().Be(expected);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(12, 0)]
    [InlineData(13, 25)]
    [InlineData(60, 50)]
    [InlineData(63, 75)]
    [InlineData(100, 100)]
    [InlineData(150, 100)]
    public void FindNearestLevel_SnapsToClosestWmiLevel(int target, byte expected)
    {
        byte[] levels = [0, 25, 50, 75, 100];
        BrightnessHelper.FindNearestLevel(levels, target).Should().Be(expected);
    }

    [Theory]
    [InlineData(0, 1000u)]   // 80 nits
    [InlineData(50, 3500u)]  // 280 nits
    [InlineData(100, 6000u)] // 480 nits
    public void SdrWhiteLevel_RoundTripsPercentAndRawValues(int percent, uint expectedRaw)
    {
        BrightnessHelper.PercentToSdrWhiteLevelRaw(percent).Should().Be(expectedRaw);
        BrightnessHelper.SdrWhiteLevelRawToPercent(expectedRaw).Should().Be(percent);
    }

    [Fact]
    public void NormalizeAndDenormalize_HandlesNonStandardDdcRanges()
    {
        BrightnessHelper.NormalizeRawBrightness(min: 0, current: 128, max: 255).Should().Be(50);
        BrightnessHelper.DenormalizeToRawBrightness(50, min: 0, max: 255).Should().Be(128u);

        BrightnessHelper.NormalizeRawBrightness(min: 20, current: 50, max: 80).Should().Be(50);
        BrightnessHelper.DenormalizeToRawBrightness(50, min: 20, max: 80).Should().Be(50u);
    }

    [Fact]
    public void ParseVcpCodes_ExtractsLuminanceAndIgnoresNestedValues()
    {
        const string capStr = "(prot(monitor)type(lcd)model(U2723QE)vcp(02 04 10 12 14(01 05 08) 60(0F 11) D6(01 04)))";
        var codes = BrightnessHelper.ParseVcpCodes(capStr);

        codes.Should().Contain([0x02, 0x04, 0x10, 0x12, 0x14, 0x60, 0xD6]);
        // 嵌套参数值不应被错误识别为顶层 VCP code
        codes.Should().NotContain([0x01, 0x05, 0x08, 0x0F, 0x11]);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // BrightnessService 容错与生命周期测试
    // ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RefreshAndSetBrightness_UnsupportedDisplay_SkipsSafelyWithoutError()
    {
        var ch1 = new Mock<IBrightnessChannel>();
        ch1.SetupGet(c => c.DeviceId).Returns("disp-1");
        ch1.SetupGet(c => c.Method).Returns(BrightnessControlMethod.DdcCi);
        ch1.SetupGet(c => c.LastKnownBrightness).Returns(70);
        ch1.Setup(c => c.TrySetBrightness(It.IsAny<int>())).Returns(true);

        _mockBackend
            .Setup(b => b.ProbeActiveChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, IBrightnessChannel> { ["disp-1"] = ch1.Object });

        await _service.RefreshCapabilitiesAsync();

        _service.GetCapability("disp-1").Should().BeEquivalentTo(new
        {
            IsSupported = true,
            Method = BrightnessControlMethod.DdcCi,
            CurrentBrightness = 70
        });

        _service.GetCapability("unsupported-disp").IsSupported.Should().BeFalse();

        // 对不支持的显示器设值直接跳过返回 false 且不抛异常
        bool result = await _service.SetBrightnessAsync("unsupported-disp", 50);
        result.Should().BeFalse();

        (await _service.GetBrightnessAsync("unsupported-disp")).Should().BeNull();
    }

    [Fact]
    public async Task SetBrightness_ChannelThrowsException_ReturnsFalseWithoutThrowing()
    {
        var faulty = new Mock<IBrightnessChannel>();
        faulty.SetupGet(c => c.DeviceId).Returns("disp-faulty");
        faulty.SetupGet(c => c.Method).Returns(BrightnessControlMethod.Wmi);
        faulty.Setup(c => c.TrySetBrightness(It.IsAny<int>())).Throws(new InvalidOperationException("WMI call canceled"));

        _mockBackend
            .Setup(b => b.ProbeActiveChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, IBrightnessChannel> { ["disp-faulty"] = faulty.Object });

        await _service.RefreshCapabilitiesAsync();

        var act = async () => await _service.SetBrightnessAsync("disp-faulty", 80);
        var result = await act.Should().NotThrowAsync();
        result.Subject.Should().BeFalse();
    }

    [Fact]
    public async Task RefreshCapabilities_DisposesOldChannels_AndBackendFailureKeepsExisting()
    {
        var oldChannel = new Mock<IBrightnessChannel>();
        oldChannel.SetupGet(c => c.DeviceId).Returns("disp-1");
        oldChannel.SetupGet(c => c.Method).Returns(BrightnessControlMethod.DdcCi);

        var newChannel = new Mock<IBrightnessChannel>();
        newChannel.SetupGet(c => c.DeviceId).Returns("disp-1");
        newChannel.SetupGet(c => c.Method).Returns(BrightnessControlMethod.HdrSdrWhiteLevel);

        _mockBackend
            .SetupSequence(b => b.ProbeActiveChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, IBrightnessChannel> { ["disp-1"] = oldChannel.Object })
            .ReturnsAsync(new Dictionary<string, IBrightnessChannel> { ["disp-1"] = newChannel.Object })
            .ThrowsAsync(new Exception("Transient probe error"));

        await _service.RefreshCapabilitiesAsync();
        _service.GetCapability("disp-1").Method.Should().Be(BrightnessControlMethod.DdcCi);

        await _service.RefreshCapabilitiesAsync();
        oldChannel.Verify(c => c.Dispose(), Times.Once);
        _service.GetCapability("disp-1").Method.Should().Be(BrightnessControlMethod.HdrSdrWhiteLevel);

        // 探测异常时不崩溃且保留既有通道
        await _service.RefreshCapabilitiesAsync();
        _service.GetCapability("disp-1").IsSupported.Should().BeTrue();

        _service.Dispose();
        newChannel.Verify(c => c.Dispose(), Times.Once);
    }

    [Fact]
    public async Task SetBrightness_ClampsRangeAndRaisesEvent()
    {
        int capturedArg = -1;
        var ch = new Mock<IBrightnessChannel>();
        ch.SetupGet(c => c.DeviceId).Returns("disp-1");
        ch.SetupGet(c => c.Method).Returns(BrightnessControlMethod.DdcCi);
        ch.Setup(c => c.TrySetBrightness(It.IsAny<int>()))
            .Callback<int>(v => capturedArg = v)
            .Returns(true);
        ch.SetupGet(c => c.LastKnownBrightness).Returns(() => capturedArg);

        _mockBackend
            .Setup(b => b.ProbeActiveChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, IBrightnessChannel> { ["disp-1"] = ch.Object });

        await _service.RefreshCapabilitiesAsync();

        (string DeviceId, int Brightness)? raised = null;
        _service.BrightnessChanged += (_, e) => raised = e;

        bool ok = await _service.SetBrightnessAsync("disp-1", 150);

        ok.Should().BeTrue();
        capturedArg.Should().Be(100);
        raised.Should().Be(("disp-1", 100));
    }
}

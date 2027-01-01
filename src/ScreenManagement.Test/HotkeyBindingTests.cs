using FluentAssertions;
using ScreenManagement.Business.Models;
using Xunit;

namespace ScreenManagement.Test;

public class HotkeyBindingTests
{
    [Theory]
    [InlineData(null, 5)]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    [InlineData(1, 1)]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(99, 10)]
    public void GetBrightnessDelaySeconds_DefaultsToFiveAndClampsToOneToTen(int? configured, int expected)
    {
        var binding = new HotkeyBinding { BrightnessDelaySeconds = configured };

        binding.GetBrightnessDelaySeconds().Should().Be(expected);
    }
}

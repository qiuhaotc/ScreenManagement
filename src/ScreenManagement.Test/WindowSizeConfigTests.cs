using FluentAssertions;
using ScreenManagement.Business.Models;
using Xunit;

namespace ScreenManagement.Test;

public class WindowSizeConfigTests
{
    [Fact]
    public void Resolve_NoRecord_UsesDefaultSize()
    {
        var (width, height) = WindowSizeConfig.Resolve(
            saved: null,
            defaultWidth: 600,
            defaultHeight: 500,
            minWidth: 480,
            minHeight: 400,
            maxWidth: 1900,
            maxHeight: 1000);

        width.Should().Be(600);
        height.Should().Be(500);
    }

    [Fact]
    public void Resolve_InvalidRecord_UsesDefaultSize()
    {
        var saved = new WindowSizeConfig { Width = 0, Height = -10 };

        var (width, height) = WindowSizeConfig.Resolve(saved, 600, 500, 480, 400, 1900, 1000);

        width.Should().Be(600);
        height.Should().Be(500);
    }

    [Fact]
    public void Resolve_ValidRecordWithinScreen_UsesSavedSize()
    {
        var saved = new WindowSizeConfig { Width = 720, Height = 560 };

        var (width, height) = WindowSizeConfig.Resolve(saved, 600, 500, 480, 400, 1900, 1000);

        width.Should().Be(720);
        height.Should().Be(560);
    }

    [Fact]
    public void Resolve_RecordLargerThanScreen_IsClampedToMaxSize()
    {
        var saved = new WindowSizeConfig { Width = 3000, Height = 2000 };

        var (width, height) = WindowSizeConfig.Resolve(saved, 600, 500, 480, 400, 1900, 1000);

        width.Should().Be(1900);
        height.Should().Be(1000);
    }

    [Fact]
    public void Resolve_RecordSmallerThanMin_IsClampedToMinSize()
    {
        var saved = new WindowSizeConfig { Width = 200, Height = 100 };

        var (width, height) = WindowSizeConfig.Resolve(saved, 600, 500, 480, 400, 1900, 1000);

        width.Should().Be(480);
        height.Should().Be(400);
    }

    [Fact]
    public void Resolve_ScreenSmallerThanMin_NeverExceedsMaxSize()
    {
        var saved = new WindowSizeConfig { Width = 1200, Height = 900 };

        var (width, height) = WindowSizeConfig.Resolve(saved, 980, 820, 760, 560, 700, 480);

        width.Should().Be(700);
        height.Should().Be(480);
    }
}

using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

/// <summary>
/// Guards restoring a remembered Log Window geometry onto the available displays: a saved
/// window must stay reachable after a monitor is removed or the resolution changes.
/// </summary>
public sealed class LogWindowPlacementTests
{
    private static readonly ScreenRect Primary = new(0, 0, 1920, 1080);
    private static readonly ScreenRect Second = new(1920, 0, 1920, 1080);

    [Fact]
    public void EnsureVisible_KeepsAFullyVisibleWindowUnchanged()
    {
        var requested = new LogWindowGeometry { X = 100, Y = 100, Width = 900, Height = 600 };

        var result = LogWindowPlacement.EnsureVisible(requested, [Primary]);

        result.X.Should().Be(100);
        result.Y.Should().Be(100);
        result.Width.Should().Be(900);
        result.Height.Should().Be(600);
    }

    [Fact]
    public void EnsureVisible_MovesAWindowThatIsEntirelyOffScreenIntoADisplay()
    {
        var requested = new LogWindowGeometry { X = 5000, Y = 2000, Width = 900, Height = 600 };

        var result = LogWindowPlacement.EnsureVisible(requested, [Primary, Second]);

        IsFullyInsideAnyDisplay(result, [Primary, Second]).Should().BeTrue();
    }

    [Fact]
    public void EnsureVisible_KeepsAWindowOnTheSecondMonitorWhenItIsStillVisible()
    {
        var requested = new LogWindowGeometry { X = 2000, Y = 100, Width = 900, Height = 600 };

        var result = LogWindowPlacement.EnsureVisible(requested, [Primary, Second]);

        result.X.Should().Be(2000);
        result.Y.Should().Be(100);
    }

    [Fact]
    public void EnsureVisible_ShrinksAWindowLargerThanTheDisplay()
    {
        var requested = new LogWindowGeometry { X = 0, Y = 0, Width = 4000, Height = 3000 };

        var result = LogWindowPlacement.EnsureVisible(requested, [Primary]);

        result.Width.Should().BeLessThanOrEqualTo(Primary.Width);
        result.Height.Should().BeLessThanOrEqualTo(Primary.Height);
        IsFullyInsideAnyDisplay(result, [Primary]).Should().BeTrue();
    }

    [Fact]
    public void EnsureVisible_WithoutDisplays_LeavesTheRequestAlone()
    {
        var requested = new LogWindowGeometry { X = -50, Y = 40, Width = 900, Height = 600 };

        var result = LogWindowPlacement.EnsureVisible(requested, []);

        result.X.Should().Be(-50);
        result.Y.Should().Be(40);
        result.Width.Should().Be(900);
        result.Height.Should().Be(600);
    }

    [Fact]
    public void EnsureVisible_PreservesTheMaximizedFlag()
    {
        var requested = new LogWindowGeometry
        {
            X = 10, Y = 10, Width = 900, Height = 600, IsMaximized = true,
        };

        LogWindowPlacement.EnsureVisible(requested, [Primary]).IsMaximized.Should().BeTrue();
    }

    [Fact]
    public void EnsureVisible_RepairsAnInvalidSizeWithTheDefaults()
    {
        var requested = new LogWindowGeometry { X = 10, Y = 10, Width = 0, Height = -5 };

        var result = LogWindowPlacement.EnsureVisible(requested, [Primary]);

        result.Width.Should().Be(LogWindowGeometry.DefaultWidth);
        result.Height.Should().Be(LogWindowGeometry.DefaultHeight);
    }

    private static bool IsFullyInsideAnyDisplay(LogWindowGeometry geometry, IReadOnlyList<ScreenRect> displays) =>
        displays.Any(display =>
            geometry.X >= display.X
            && geometry.Y >= display.Y
            && geometry.X + geometry.Width <= display.Right
            && geometry.Y + geometry.Height <= display.Bottom);
}

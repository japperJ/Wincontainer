using FluentAssertions;
using WinContainers_App.Services;

namespace WinContainers.Tests.Unit;

public sealed class DownloadIndicatorLayoutTests
{
    [Theory]
    [InlineData(10, 20, 100, 40, 1.0, 10, 20, 100, 40)]
    [InlineData(10, 20, 100, 40, 1.5, 15, 30, 150, 60)]
    [InlineData(0, 0, 16, 16, 1.25, 0, 0, 20, 20)]
    [InlineData(10.4, 20.6, 95.5, 31.2, 2.0, 21, 41, 191, 62)]
    [InlineData(10.2, 20.4, 88.8, 16.6, 1.25, 13, 26, 111, 21)]
    public void ComputePassthroughRect_ScalesDipBoundsToRoundedPhysicalPixels(
        double x,
        double y,
        double width,
        double height,
        double scale,
        int expectedX,
        int expectedY,
        int expectedWidth,
        int expectedHeight)
    {
        var rect = DownloadIndicatorLayout.ComputePassthroughRect(
            isVisible: true,
            x,
            y,
            width,
            height,
            scale);

        rect.Should().Be(new PassthroughRect(expectedX, expectedY, expectedWidth, expectedHeight));
    }

    [Theory]
    [InlineData(false, 10, 20, 100, 40, 1.0)]
    [InlineData(true, 10, 20, 0, 40, 1.0)]
    [InlineData(true, 10, 20, 100, 0, 1.0)]
    [InlineData(true, 10, 20, -1, 40, 1.0)]
    [InlineData(true, 10, 20, 100, -1, 1.0)]
    [InlineData(true, 10, 20, 100, 40, 0)]
    [InlineData(true, 10, 20, 100, 40, -1.5)]
    [InlineData(true, 10, 20, 100, 40, double.NaN)]
    [InlineData(true, 10, 20, 100, 40, double.PositiveInfinity)]
    [InlineData(true, double.NaN, 20, 100, 40, 1.0)]
    [InlineData(true, 10, double.PositiveInfinity, 100, 40, 1.0)]
    [InlineData(true, 10, 20, double.NaN, 40, 1.0)]
    [InlineData(true, 10, 20, 100, double.NegativeInfinity, 1.0)]
    public void ComputePassthroughRect_WhenHiddenInvalidOrUnscalable_ReturnsNull(
        bool isVisible,
        double x,
        double y,
        double width,
        double height,
        double scale)
    {
        DownloadIndicatorLayout.ComputePassthroughRect(isVisible, x, y, width, height, scale)
            .Should().BeNull();
    }

    [Theory]
    [InlineData(138, 1.0, 138)]
    [InlineData(138, 1.5, 92)]
    [InlineData(0, 2.0, 0)]
    [InlineData(144, 1.25, 115.2)]
    public void ComputeRightPaddingDip_ConvertsPhysicalInsetToDip(
        double rightInset,
        double scale,
        double expected)
    {
        DownloadIndicatorLayout.ComputeRightPaddingDip(rightInset, scale)
            .Should().BeApproximately(expected, 0.0001);
    }

    [Theory]
    [InlineData(-1, 1.0)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(138, 0)]
    [InlineData(138, -2)]
    [InlineData(138, double.NaN)]
    [InlineData(138, double.PositiveInfinity)]
    public void ComputeRightPaddingDip_WithInvalidInsetOrScale_ReturnsNull(double rightInset, double scale)
    {
        DownloadIndicatorLayout.ComputeRightPaddingDip(rightInset, scale).Should().BeNull();
    }

    [Fact]
    public void Reconcile_WithNoExistingRegions_AddsDesiredRectAndClaimsOwnership()
    {
        var desired = new PassthroughRect(10, 20, 100, 40);

        var update = DownloadIndicatorLayout.ReconcilePassthroughRegions([], null, desired);

        update.Changed.Should().BeTrue();
        update.OwnedRect.Should().Be(desired);
        update.Regions.Should().Equal(desired);
    }

    [Fact]
    public void Reconcile_PreservesOtherOwnersRegionsWhenAddingTheIndicator()
    {
        var other = new PassthroughRect(1, 2, 3, 4);
        var desired = new PassthroughRect(10, 20, 100, 40);

        var update = DownloadIndicatorLayout.ReconcilePassthroughRegions([other], null, desired);

        update.Changed.Should().BeTrue();
        update.OwnedRect.Should().Be(desired);
        update.Regions.Should().Equal(other, desired);
    }

    [Fact]
    public void Reconcile_UnchangedOwnedRect_LeavesRegionsAndOwnershipUntouched()
    {
        var other = new PassthroughRect(1, 2, 3, 4);
        var owned = new PassthroughRect(10, 20, 100, 40);

        var update = DownloadIndicatorLayout.ReconcilePassthroughRegions([other, owned], owned, owned);

        update.Changed.Should().BeFalse();
        update.OwnedRect.Should().Be(owned);
        update.Regions.Should().Equal(other, owned);
    }

    [Fact]
    public void Reconcile_WhenAnotherSyncClobberedTheOwnedRect_RestoresIt()
    {
        var other = new PassthroughRect(1, 2, 3, 4);
        var owned = new PassthroughRect(10, 20, 100, 40);

        var update = DownloadIndicatorLayout.ReconcilePassthroughRegions([other], owned, owned);

        update.Changed.Should().BeTrue("the indicator rect must be restored after another owner replaced the list");
        update.OwnedRect.Should().Be(owned);
        update.Regions.Should().Equal(other, owned);
    }

    [Fact]
    public void Reconcile_MovedOwnedRect_ReplacesPreviousRectAndKeepsOtherOwners()
    {
        var other = new PassthroughRect(1, 2, 3, 4);
        var previous = new PassthroughRect(10, 20, 100, 40);
        var desired = new PassthroughRect(10, 20, 110, 40);

        var update = DownloadIndicatorLayout.ReconcilePassthroughRegions([other, previous], previous, desired);

        update.Changed.Should().BeTrue();
        update.OwnedRect.Should().Be(desired);
        update.Regions.Should().Equal(other, desired);
    }

    [Fact]
    public void Reconcile_HiddenIndicator_RemovesOnlyOwnedRectAndKeepsOtherOwners()
    {
        var other = new PassthroughRect(1, 2, 3, 4);
        var owned = new PassthroughRect(10, 20, 100, 40);

        var update = DownloadIndicatorLayout.ReconcilePassthroughRegions([other, owned], owned, null);

        update.Changed.Should().BeTrue();
        update.OwnedRect.Should().BeNull();
        update.Regions.Should().Equal(other);
    }

    [Fact]
    public void Reconcile_HiddenIndicatorWithNoOwnedRect_DoesNotClearUnrelatedRegions()
    {
        var other = new PassthroughRect(1, 2, 3, 4);

        var update = DownloadIndicatorLayout.ReconcilePassthroughRegions([other], null, null);

        update.Changed.Should().BeFalse();
        update.OwnedRect.Should().BeNull();
        update.Regions.Should().Equal(other);
    }

    [Fact]
    public void Reconcile_HiddenIndicatorThatOwnedTheOnlyRegion_ReturnsEmptyListForClear()
    {
        var owned = new PassthroughRect(10, 20, 100, 40);

        var update = DownloadIndicatorLayout.ReconcilePassthroughRegions([owned], owned, null);

        update.Changed.Should().BeTrue();
        update.OwnedRect.Should().BeNull();
        update.Regions.Should().BeEmpty();
    }

    [Fact]
    public void Reconcile_IdenticalRectOwnedByAnotherElement_IsNotClaimedOrRemoved()
    {
        var shared = new PassthroughRect(10, 20, 100, 40);

        var acquire = DownloadIndicatorLayout.ReconcilePassthroughRegions([shared], null, shared);
        acquire.Changed.Should().BeFalse();
        acquire.OwnedRect.Should().BeNull("an existing identical rect belongs to another owner");
        acquire.Regions.Should().Equal(shared);

        var hide = DownloadIndicatorLayout.ReconcilePassthroughRegions([shared], acquire.OwnedRect, null);
        hide.Changed.Should().BeFalse();
        hide.OwnedRect.Should().BeNull();
        hide.Regions.Should().Equal(shared);
    }
}

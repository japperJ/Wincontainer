using FluentAssertions;
using WinContainers.Core;

namespace WinContainers.Tests.Unit;

public sealed class UpgradeActivityTests
{
    [Fact]
    public void IdleState_HasNoActiveUpgradeAndNoVisibleText()
    {
        var activity = new UpgradeActivity();

        activity.ActiveKind.Should().Be(UpgradeKind.None);
        activity.IsActive.Should().BeFalse();
        activity.IsIndeterminate.Should().BeFalse();
        activity.Percent.Should().BeNull();
        activity.StatusText.Should().BeNull();
        activity.Tooltip.Should().BeNull();
        activity.AccessibleName.Should().BeNull();
    }

    [Fact]
    public void StartingInstalledWinContainersUpdate_ShowsDeterminateDownloadWording()
    {
        var activity = new UpgradeActivity();

        activity.TryStartWinContainers("1.2.3", portable: false).Should().BeTrue();

        activity.ActiveKind.Should().Be(UpgradeKind.WinContainers);
        activity.IsActive.Should().BeTrue();
        activity.IsIndeterminate.Should().BeFalse();
        activity.Version.Should().Be("1.2.3");
        activity.IsPortable.Should().BeFalse();
        activity.Percent.Should().Be(0);
        activity.StatusText.Should().Be("Downloading WinContainers 1.2.3 - 0%");
        activity.Tooltip.Should().Be(activity.StatusText);
        activity.AccessibleName.Should().Be(
            "Downloading WinContainers 1.2.3, 0 percent. Activate to open update settings.");
    }

    [Theory]
    [InlineData(42, 42)]
    [InlineData(100, 100)]
    [InlineData(101, 100)]
    [InlineData(-5, 0)]
    public void UpdatingPercent_ClampsToZeroThroughOneHundredAndUpdatesDerivedStrings(
        int reportedPercent,
        int expectedPercent)
    {
        var activity = new UpgradeActivity();
        activity.TryStartWinContainers("1.2.3", portable: false);

        activity.UpdatePercent(reportedPercent).Should().BeTrue();

        activity.Percent.Should().Be(expectedPercent);
        activity.StatusText.Should().Be($"Downloading WinContainers 1.2.3 - {expectedPercent}%");
        activity.Tooltip.Should().Be(activity.StatusText);
        activity.AccessibleName.Should().Be(
            $"Downloading WinContainers 1.2.3, {expectedPercent} percent. {UpgradeActivity.ActivateToOpenUpdateSettingsHint}");
    }

    [Fact]
    public void SpecExample_AtFortyTwoPercent_MatchesAgreedWording()
    {
        var activity = new UpgradeActivity();
        activity.TryStartWinContainers("1.2.3", portable: false);

        activity.UpdatePercent(42);

        activity.StatusText.Should().Be("Downloading WinContainers 1.2.3 - 42%");
        activity.Tooltip.Should().Be("Downloading WinContainers 1.2.3 - 42%");
        activity.AccessibleName.Should().Be(
            "Downloading WinContainers 1.2.3, 42 percent. Activate to open update settings.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(37)]
    [InlineData(100)]
    public void PortableWinContainersUpdate_PreservesPortableInstructionsWithPercent(int percent)
    {
        var activity = new UpgradeActivity();
        activity.TryStartWinContainers("1.2.3", portable: true);

        activity.UpdatePercent(percent);

        activity.IsPortable.Should().BeTrue();
        activity.StatusText.Should().Be(
            $"Downloading the portable update - {percent}%. Close WinContainers and replace the portable folder when prompted.");
        activity.Tooltip.Should().Be(activity.StatusText);
        activity.AccessibleName.Should().Be(
            $"Downloading the portable update, {percent} percent. Close WinContainers and replace the portable folder when prompted. {UpgradeActivity.ActivateToOpenUpdateSettingsHint}");
    }

    [Fact]
    public void StartingWslcUpdate_IsIndeterminateAndKeepsUnchangedDownloadingWording()
    {
        var activity = new UpgradeActivity();

        activity.TryStartWslc("2.0.1").Should().BeTrue();

        activity.ActiveKind.Should().Be(UpgradeKind.Wslc);
        activity.IsActive.Should().BeTrue();
        activity.IsIndeterminate.Should().BeTrue();
        activity.Version.Should().Be("2.0.1");
        activity.Percent.Should().BeNull();
        activity.StatusText.Should().Be("Downloading WSLC 2.0.1...");
        activity.Tooltip.Should().Be("Downloading WSLC 2.0.1...");
        activity.AccessibleName.Should().Be(
            "Downloading WSLC 2.0.1... Activate to open update settings.");

        activity.UpdatePercent(50).Should().BeFalse();
        activity.Percent.Should().BeNull();
        activity.StatusText.Should().Be("Downloading WSLC 2.0.1...");
    }

    [Fact]
    public void StartingAnotherUpgrade_WhileWinContainersUpdateIsActive_IsRefusedAndKeepsCurrentState()
    {
        var activity = new UpgradeActivity();
        activity.TryStartWinContainers("1.2.3", portable: false);
        activity.UpdatePercent(42);

        activity.TryStartWslc("2.0.1").Should().BeFalse();
        activity.TryStartWinContainers("9.9.9", portable: true).Should().BeFalse();

        activity.ActiveKind.Should().Be(UpgradeKind.WinContainers);
        activity.Version.Should().Be("1.2.3");
        activity.IsPortable.Should().BeFalse();
        activity.Percent.Should().Be(42);
        activity.StatusText.Should().Be("Downloading WinContainers 1.2.3 - 42%");
    }

    [Fact]
    public void StartingAnotherUpgrade_WhileWslcUpdateIsActive_IsRefusedAndKeepsCurrentState()
    {
        var activity = new UpgradeActivity();
        activity.TryStartWslc("2.0.1");

        activity.TryStartWinContainers("1.2.3", portable: false).Should().BeFalse();
        activity.TryStartWslc("2.1.0").Should().BeFalse();

        activity.ActiveKind.Should().Be(UpgradeKind.Wslc);
        activity.Version.Should().Be("2.0.1");
        activity.Percent.Should().BeNull();
        activity.IsIndeterminate.Should().BeTrue();
        activity.StatusText.Should().Be("Downloading WSLC 2.0.1...");
    }

    [Fact]
    public void Clear_AfterWinContainersUpdate_ReturnsToIdleWithNoVisibleText()
    {
        var activity = new UpgradeActivity();
        activity.TryStartWinContainers("1.2.3", portable: false);
        activity.UpdatePercent(42);

        activity.Clear();

        AssertIdle(activity);
        activity.UpdatePercent(50).Should().BeFalse();
        activity.Percent.Should().BeNull();
    }

    [Fact]
    public void Clear_AfterWslcUpdate_ReturnsToIdleWithNoVisibleText()
    {
        var activity = new UpgradeActivity();
        activity.TryStartWslc("2.0.1");

        activity.Clear();

        AssertIdle(activity);
        activity.UpdatePercent(50).Should().BeFalse();
    }

    [Fact]
    public void StartingAnotherUpgrade_AfterWslcUpdateClears_IsAllowed()
    {
        var activity = new UpgradeActivity();
        activity.TryStartWslc("2.0.1").Should().BeTrue();

        activity.Clear();
        activity.TryStartWinContainers("1.2.3", portable: false).Should().BeTrue();

        activity.ActiveKind.Should().Be(UpgradeKind.WinContainers);
        activity.IsActive.Should().BeTrue();
        activity.IsIndeterminate.Should().BeFalse();
        activity.Percent.Should().Be(0);
        activity.StatusText.Should().Be("Downloading WinContainers 1.2.3 - 0%");
    }

    private static void AssertIdle(UpgradeActivity activity)
    {
        activity.ActiveKind.Should().Be(UpgradeKind.None);
        activity.IsActive.Should().BeFalse();
        activity.IsIndeterminate.Should().BeFalse();
        activity.Version.Should().BeNull();
        activity.IsPortable.Should().BeFalse();
        activity.Percent.Should().BeNull();
        activity.StatusText.Should().BeNull();
        activity.Tooltip.Should().BeNull();
        activity.AccessibleName.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void StartingWinContainersUpdate_WithBlankVersion_ThrowsAndStaysIdle(string version)
    {
        var activity = new UpgradeActivity();

        activity.Invoking(a => a.TryStartWinContainers(version, portable: false))
            .Should().Throw<ArgumentException>();

        AssertIdle(activity);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void StartingWslcUpdate_WithBlankVersion_ThrowsAndStaysIdle(string version)
    {
        var activity = new UpgradeActivity();

        activity.Invoking(a => a.TryStartWslc(version))
            .Should().Throw<ArgumentException>();

        AssertIdle(activity);
    }

    [Theory]
    [InlineData(UpgradeKind.WinContainers, UpgradeOutcome.Completed, "WinContainers update finished.")]
    [InlineData(UpgradeKind.WinContainers, UpgradeOutcome.Failed, "WinContainers update failed.")]
    [InlineData(UpgradeKind.WinContainers, UpgradeOutcome.Cancelled, "Update cancelled.")]
    [InlineData(UpgradeKind.Wslc, UpgradeOutcome.Completed, "WSLC update finished.")]
    [InlineData(UpgradeKind.Wslc, UpgradeOutcome.Failed, "WSLC update failed.")]
    [InlineData(UpgradeKind.Wslc, UpgradeOutcome.Cancelled, "Update cancelled.")]
    public void FinishedAnnouncement_ShouldDescribeTheTerminalOutcome(
        UpgradeKind kind,
        UpgradeOutcome outcome,
        string expected)
    {
        UpgradeActivity.FinishedAnnouncement(kind, outcome).Should().Be(expected);
    }
}

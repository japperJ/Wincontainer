using FluentAssertions;
using WinContainers.Core;
using WinContainers_App.Services;

namespace WinContainers.Tests.Unit;

public sealed class UpdateSettingsDisplayTests
{
    private const string DefaultAppStatus = "Use Check for updates to look for a newer WinContainers release.";
    private const string DefaultWslcStatus = "Use Check for updates to look for a newer WSLC release.";

    [Fact]
    public void IdleDefaults_ShowNoProgressAndDisableUnavailableUpdateActions()
    {
        var display = UpdateSettingsDisplay.FromSnapshot(Snapshot());

        display.AppUpdateStatus.Should().Be(DefaultAppStatus);
        display.IsAppProgressVisible.Should().BeFalse();
        display.AppProgressValue.Should().Be(0);
        display.IsAppProgressIndeterminate.Should().BeFalse();
        display.WslcUpdateStatus.Should().Be(DefaultWslcStatus);
        display.IsWslcProgressVisible.Should().BeFalse();
        display.IsWslcProgressIndeterminate.Should().BeTrue();

        display.IsCheckAppUpdateEnabled.Should().BeTrue();
        display.IsInstallAppUpdateEnabled.Should().BeFalse();
        display.IsDeferAppUpdateEnabled.Should().BeFalse();
        display.IsCheckWslcUpdateEnabled.Should().BeTrue();
        display.IsUpdateWslcEnabled.Should().BeFalse();
    }

    [Fact]
    public void AvailableUpdates_EnableInstallDeferAndUpdateWhenIdle()
    {
        var display = UpdateSettingsDisplay.FromSnapshot(Snapshot(
            appAvailable: true,
            wslcAvailable: true));

        display.IsCheckAppUpdateEnabled.Should().BeTrue();
        display.IsInstallAppUpdateEnabled.Should().BeTrue();
        display.IsDeferAppUpdateEnabled.Should().BeTrue();
        display.IsCheckWslcUpdateEnabled.Should().BeTrue();
        display.IsUpdateWslcEnabled.Should().BeTrue();
    }

    [Fact]
    public void CheckingAppUpdate_DisablesOnlyAppUpdateActions()
    {
        var display = UpdateSettingsDisplay.FromSnapshot(Snapshot(
            appAvailable: true,
            checkingApp: true,
            wslcAvailable: true));

        display.IsCheckAppUpdateEnabled.Should().BeFalse();
        display.IsInstallAppUpdateEnabled.Should().BeFalse();
        display.IsDeferAppUpdateEnabled.Should().BeFalse();
        display.IsCheckWslcUpdateEnabled.Should().BeTrue();
        display.IsUpdateWslcEnabled.Should().BeTrue();
    }

    [Fact]
    public void CheckingWslcUpdate_DisablesOnlyWslcUpdateActions()
    {
        var display = UpdateSettingsDisplay.FromSnapshot(Snapshot(
            appAvailable: true,
            wslcAvailable: true,
            checkingWslc: true));

        display.IsCheckAppUpdateEnabled.Should().BeTrue();
        display.IsInstallAppUpdateEnabled.Should().BeTrue();
        display.IsDeferAppUpdateEnabled.Should().BeTrue();
        display.IsCheckWslcUpdateEnabled.Should().BeFalse();
        display.IsUpdateWslcEnabled.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ActiveWinContainersUpdate_ShowsDeterminateAppProgressAndDisablesBothSections(bool portable)
    {
        var status = portable
            ? "Downloading the portable update - 42%. Close WinContainers and replace the portable folder when prompted."
            : "Downloading WinContainers 1.2.3 - 42%";
        var display = UpdateSettingsDisplay.FromSnapshot(Snapshot(
            activeKind: UpdateKind.WinContainers,
            activePercent: 42,
            appStatus: status,
            appAvailable: true,
            wslcAvailable: true));

        display.AppUpdateStatus.Should().Be(status);
        display.IsAppProgressVisible.Should().BeTrue();
        display.AppProgressValue.Should().Be(42);
        display.IsAppProgressIndeterminate.Should().BeFalse();
        display.WslcUpdateStatus.Should().Be(DefaultWslcStatus);
        display.IsWslcProgressVisible.Should().BeFalse();
        display.IsWslcProgressIndeterminate.Should().BeTrue();

        display.IsCheckAppUpdateEnabled.Should().BeFalse();
        display.IsInstallAppUpdateEnabled.Should().BeFalse();
        display.IsDeferAppUpdateEnabled.Should().BeFalse();
        display.IsCheckWslcUpdateEnabled.Should().BeFalse();
        display.IsUpdateWslcEnabled.Should().BeFalse();
    }

    [Fact]
    public void ActiveWslcUpdate_ShowsIndeterminateWslcProgressAndDisablesBothSections()
    {
        const string status = "Downloading WSLC 2.0.1...";
        var display = UpdateSettingsDisplay.FromSnapshot(Snapshot(
            activeKind: UpdateKind.Wslc,
            activePercent: null,
            wslcStatus: status,
            appAvailable: true,
            wslcAvailable: true));

        display.AppUpdateStatus.Should().Be(DefaultAppStatus);
        display.IsAppProgressVisible.Should().BeFalse();
        display.AppProgressValue.Should().Be(0);
        display.IsAppProgressIndeterminate.Should().BeFalse();
        display.WslcUpdateStatus.Should().Be(status);
        display.IsWslcProgressVisible.Should().BeTrue();
        display.IsWslcProgressIndeterminate.Should().BeTrue();

        display.IsCheckAppUpdateEnabled.Should().BeFalse();
        display.IsInstallAppUpdateEnabled.Should().BeFalse();
        display.IsDeferAppUpdateEnabled.Should().BeFalse();
        display.IsCheckWslcUpdateEnabled.Should().BeFalse();
        display.IsUpdateWslcEnabled.Should().BeFalse();
    }

    [Fact]
    public void ActiveWinContainersUpdateWithoutPercent_ClampsProgressValueToZero()
    {
        var display = UpdateSettingsDisplay.FromSnapshot(Snapshot(
            activeKind: UpdateKind.WinContainers,
            activePercent: null,
            appAvailable: true));

        display.IsAppProgressVisible.Should().BeTrue();
        display.AppProgressValue.Should().Be(0);
    }

    private static UpdateStateSnapshot Snapshot(
        UpdateKind activeKind = UpdateKind.None,
        int? activePercent = null,
        string appStatus = DefaultAppStatus,
        string wslcStatus = DefaultWslcStatus,
        bool checkingApp = false,
        bool appAvailable = false,
        bool checkingWslc = false,
        bool wslcAvailable = false) =>
        new(
            activeKind,
            activePercent,
            activeKind == UpdateKind.None ? null : appStatus,
            activeKind == UpdateKind.None ? null : "Accessible status",
            checkingApp,
            appAvailable,
            appStatus,
            checkingWslc,
            wslcAvailable,
            wslcStatus);
}

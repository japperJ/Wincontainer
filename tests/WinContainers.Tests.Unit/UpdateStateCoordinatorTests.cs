using FluentAssertions;
using WinContainers.Core;

namespace WinContainers.Tests.Unit;

public sealed class UpdateStateCoordinatorTests
{
    [Fact]
    public void IdleSnapshot_ExposesDefaultsAndNoActivePerformanceState()
    {
        var coordinator = new UpdateStateCoordinator<string, string>();

        var state = coordinator.Current;

        state.ActiveKind.Should().Be(UpdateKind.None);
        state.ActivePercent.Should().BeNull();
        state.ActiveTooltip.Should().BeNull();
        state.ActiveAccessibleName.Should().BeNull();
        state.IsUpdateActive.Should().BeFalse();
        state.IsUpdateIndeterminate.Should().BeFalse();
        state.IsWinContainersUpdateActive.Should().BeFalse();
        state.IsWslcUpdateActive.Should().BeFalse();
        state.IsCheckingAppUpdate.Should().BeFalse();
        state.AppUpdateAvailable.Should().BeFalse();
        state.AppUpdateStatus.Should().Be(UpdateStateCoordinator<string, string>.DefaultAppUpdateStatus);
        state.IsCheckingWslcUpdate.Should().BeFalse();
        state.WslcUpdateAvailable.Should().BeFalse();
        state.WslcUpdateStatus.Should().Be(UpdateStateCoordinator<string, string>.DefaultWslcUpdateStatus);
    }

    [Fact]
    public void InjectDispatch_QueuesStateChangedBeforeAnnouncementAndHandlersSeeCommittedSnapshot()
    {
        var dispatcher = new RecordingDispatcher();
        var coordinator = new UpdateStateCoordinator<string, string>(dispatcher.Post);
        var events = new List<string>();
        UpdateStateSnapshot? seenInStateChanged = null;
        string? seenAnnouncement = null;
        coordinator.StateChanged += (_, _) =>
        {
            events.Add("state");
            seenInStateChanged = coordinator.Current;
        };
        coordinator.AnnouncementRequested += (_, message) =>
        {
            events.Add("announce");
            seenAnnouncement = message;
        };

        coordinator.TryStartWinContainersUpdate("1.2.3", portable: false).Should().BeTrue();

        dispatcher.Pending.Should().HaveCount(2);
        events.Should().BeEmpty("notifications stay queued until the UI dispatcher runs them");
        dispatcher.Drain();

        events.Should().Equal("state", "announce");
        seenInStateChanged.Should().NotBeNull();
        seenInStateChanged!.ActiveKind.Should().Be(UpdateKind.WinContainers);
        seenInStateChanged.ActivePercent.Should().Be(0);
        seenInStateChanged.ActiveTooltip.Should().Be("Downloading WinContainers 1.2.3 - 0%");
        seenInStateChanged.AppUpdateStatus.Should().Be(seenInStateChanged.ActiveTooltip, "the title-bar tooltip mirrors the Settings status line");
        seenInStateChanged.ActiveAccessibleName.Should().Be(
            "Downloading WinContainers 1.2.3, 0 percent. Activate to open update settings.");
        seenInStateChanged.IsWinContainersUpdateActive.Should().BeTrue();
        seenAnnouncement.Should().Be("Downloading WinContainers 1.2.3 - 0%");

        events.Clear();
        coordinator.ReportWinContainersUpdateProgress(42);

        dispatcher.Pending.Should().ContainSingle("percent ticks notify state only, never a live-region announcement");
        dispatcher.Drain();
        events.Should().Equal("state");
        var progressed = coordinator.Current;
        progressed.ActivePercent.Should().Be(42);
        progressed.ActiveTooltip.Should().Be("Downloading WinContainers 1.2.3 - 42%");
        progressed.AppUpdateStatus.Should().Be(progressed.ActiveTooltip);
        progressed.ActiveAccessibleName.Should().Be(
            "Downloading WinContainers 1.2.3, 42 percent. Activate to open update settings.");
    }

    [Fact]
    public void StartingWslcUpdate_IsIndeterminateAndIgnoresProgressTicks()
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        var stateChanges = 0;
        var announcements = new List<string>();
        coordinator.StateChanged += (_, _) => stateChanges++;
        coordinator.AnnouncementRequested += (_, message) => announcements.Add(message);

        coordinator.TryStartWslcUpdate("2.0.1").Should().BeTrue();

        var active = coordinator.Current;
        active.ActiveKind.Should().Be(UpdateKind.Wslc);
        active.ActivePercent.Should().BeNull();
        active.IsUpdateActive.Should().BeTrue();
        active.IsUpdateIndeterminate.Should().BeTrue();
        active.IsWslcUpdateActive.Should().BeTrue();
        active.IsWinContainersUpdateActive.Should().BeFalse();
        active.ActiveTooltip.Should().Be("Downloading WSLC 2.0.1...");
        active.ActiveAccessibleName.Should().Be(
            "Downloading WSLC 2.0.1... Activate to open update settings.");
        active.WslcUpdateStatus.Should().Be(active.ActiveTooltip);
        stateChanges.Should().Be(1);
        announcements.Should().Equal("Downloading WSLC 2.0.1...");

        coordinator.ReportWinContainersUpdateProgress(50);

        stateChanges.Should().Be(1);
        announcements.Should().ContainSingle();
        coordinator.Current.ActivePercent.Should().BeNull();
        coordinator.Current.ActiveTooltip.Should().Be("Downloading WSLC 2.0.1...");
    }

    [Fact]
    public void ProgressUpdates_ClampPercentAndSkipUnchangedTicksWithoutAnnouncing()
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        var stateChanges = 0;
        var announcementCount = 0;
        coordinator.StateChanged += (_, _) => stateChanges++;
        coordinator.AnnouncementRequested += (_, _) => announcementCount++;
        coordinator.TryStartWinContainersUpdate("1.2.3", portable: false);
        stateChanges = 0;
        announcementCount = 0;

        coordinator.ReportWinContainersUpdateProgress(42);
        coordinator.ReportWinContainersUpdateProgress(42);
        coordinator.ReportWinContainersUpdateProgress(150);

        stateChanges.Should().Be(2);
        announcementCount.Should().Be(0);
        coordinator.Current.ActivePercent.Should().Be(100);
        coordinator.Current.ActiveTooltip.Should().Be("Downloading WinContainers 1.2.3 - 100%");
        coordinator.Current.AppUpdateStatus.Should().Be("Downloading WinContainers 1.2.3 - 100%");

        coordinator.ReportWinContainersUpdateProgress(-5);
        coordinator.Current.ActivePercent.Should().Be(0);
        coordinator.Current.ActiveTooltip.Should().Be("Downloading WinContainers 1.2.3 - 0%");
        coordinator.Current.AppUpdateStatus.Should().Be("Downloading WinContainers 1.2.3 - 0%");
        announcementCount.Should().Be(0);
    }

    [Fact]
    public void PortableDownload_KeepsPortableStatusTooltipAndAccessibleWording()
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        coordinator.TryStartWinContainersUpdate("1.2.3", portable: true);
        coordinator.ReportWinContainersUpdateProgress(37);

        var state = coordinator.Current;

        state.ActiveTooltip.Should().Be(
            "Downloading the portable update - 37%. Close WinContainers and replace the portable folder when prompted.");
        state.AppUpdateStatus.Should().Be(state.ActiveTooltip);
        state.ActiveAccessibleName.Should().Be(
            $"Downloading the portable update, 37 percent. Close WinContainers and replace the portable folder when prompted. {UpdateActivity.ActivateToOpenUpdateSettingsHint}");
    }

    [Fact]
    public void SingleFlightGuard_RefusesOtherKindsAndKeepsActiveSnapshotWithoutNotifications()
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        coordinator.TryStartWinContainersUpdate("1.2.3", portable: false);
        coordinator.ReportWinContainersUpdateProgress(42);
        var stateChanges = 0;
        var announcements = 0;
        coordinator.StateChanged += (_, _) => stateChanges++;
        coordinator.AnnouncementRequested += (_, _) => announcements++;
        var before = coordinator.Current;

        coordinator.TryStartWslcUpdate("2.0.1").Should().BeFalse();
        coordinator.TryStartWinContainersUpdate("9.9.9", portable: true).Should().BeFalse();

        stateChanges.Should().Be(0);
        announcements.Should().Be(0);
        coordinator.Current.Should().Be(before);

        coordinator.ClearUpdateActivity(UpdateOutcome.Completed);
        stateChanges = 0;
        announcements = 0;

        coordinator.TryStartWslcUpdate("2.0.1").Should().BeTrue();
        var wslcBefore = coordinator.Current;
        coordinator.TryStartWinContainersUpdate("1.2.3", portable: false).Should().BeFalse();
        coordinator.TryStartWslcUpdate("2.1.0").Should().BeFalse();

        stateChanges.Should().Be(1, "only the successful WSLC start notified");
        announcements.Should().Be(1);
        coordinator.Current.Should().Be(wslcBefore);
        coordinator.Current.ActiveKind.Should().Be(UpdateKind.Wslc);
        coordinator.Current.ActivePercent.Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompletedClear_AnnouncesExplicitTerminalStatusAndReturnsToIdle(bool wslc)
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        var events = new List<string>();
        string? announcement = null;
        coordinator.StateChanged += (_, _) => events.Add("state");
        coordinator.AnnouncementRequested += (_, message) =>
        {
            events.Add("announce");
            announcement = message;
        };
        if (wslc)
        {
            coordinator.TryStartWslcUpdate("2.0.1");
            coordinator.WslcUpdateStatus = "WSLC updated. Restart Windows if wslc is not available yet.";
        }
        else
        {
            coordinator.TryStartWinContainersUpdate("1.2.3", portable: false);
            coordinator.AppUpdateStatus = "Update downloaded. WinContainers will restart to apply it.";
        }

        events.Clear();
        announcement = null;
        coordinator.ClearUpdateActivity(UpdateOutcome.Completed);

        events.Should().Equal("state", "announce");
        announcement.Should().Be(wslc
            ? "WSLC updated. Restart Windows if wslc is not available yet."
            : "Update downloaded. WinContainers will restart to apply it.");
        var state = coordinator.Current;
        state.IsUpdateActive.Should().BeFalse();
        state.ActiveTooltip.Should().BeNull();
        state.ActiveAccessibleName.Should().BeNull();
        state.ActivePercent.Should().BeNull();
        state.AppUpdateStatus.Should().Be(wslc
            ? UpdateStateCoordinator<string, string>.DefaultAppUpdateStatus
            : "Update downloaded. WinContainers will restart to apply it.");
        state.WslcUpdateStatus.Should().Be(wslc
            ? "WSLC updated. Restart Windows if wslc is not available yet."
            : UpdateStateCoordinator<string, string>.DefaultWslcUpdateStatus);
    }

    [Fact]
    public void CancelledClear_AnnouncesExplicitTerminalStatusWhenPresent()
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        var announcements = new List<string>();
        coordinator.AnnouncementRequested += (_, message) => announcements.Add(message);
        coordinator.TryStartWinContainersUpdate("1.2.3", portable: false);
        coordinator.AppUpdateStatus = "Update cancelled.";
        announcements.Clear();

        coordinator.ClearUpdateActivity(UpdateOutcome.Cancelled);

        announcements.Should().Equal("Update cancelled.");
        coordinator.Current.IsUpdateActive.Should().BeFalse();
        coordinator.Current.AppUpdateStatus.Should().Be("Update cancelled.");
    }

    [Theory]
    [InlineData(true, "WSLC update cancelled.")]
    [InlineData(false, "WinContainers update cancelled.")]
    public void CancelledClear_WithoutTerminalStatusUsesGenericOutcomeAnnouncement(
        bool wslc,
        string expectedAnnouncement)
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        var announcements = new List<string>();
        coordinator.AnnouncementRequested += (_, message) => announcements.Add(message);
        if (wslc)
        {
            coordinator.TryStartWslcUpdate("2.0.1");
        }
        else
        {
            coordinator.TryStartWinContainersUpdate("1.2.3", portable: false);
        }

        announcements.Clear();
        coordinator.ClearUpdateActivity(UpdateOutcome.Cancelled);

        announcements.Should().Equal(expectedAnnouncement);
    }

    [Theory]
    [InlineData(true, "WinContainers update failed.", "Update install failed: secret detail")]
    [InlineData(false, "WSLC update failed.", "WSLC update failed: secret detail")]
    public void FailedClear_AnnouncesGenericOutcomeNeverDetailedStatusOrRawErrorText(
        bool winContainers,
        string expectedAnnouncement,
        string detailedStatus)
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        var announcements = new List<string>();
        coordinator.AnnouncementRequested += (_, message) => announcements.Add(message);
        if (winContainers)
        {
            coordinator.TryStartWinContainersUpdate("1.2.3", portable: false);
            coordinator.AppUpdateStatus = detailedStatus;
        }
        else
        {
            coordinator.TryStartWslcUpdate("2.0.1");
            coordinator.WslcUpdateStatus = detailedStatus;
        }

        announcements.Clear();
        coordinator.ClearUpdateActivity(UpdateOutcome.Failed);

        announcements.Should().Equal(expectedAnnouncement);
        announcements.Should().NotContain(message => message.Contains("secret", StringComparison.Ordinal));
        coordinator.Current.IsUpdateActive.Should().BeFalse();
        coordinator.Current.AppUpdateStatus.Should().Be(winContainers
            ? detailedStatus
            : UpdateStateCoordinator<string, string>.DefaultAppUpdateStatus);
        coordinator.Current.WslcUpdateStatus.Should().Be(winContainers
            ? UpdateStateCoordinator<string, string>.DefaultWslcUpdateStatus
            : detailedStatus);
    }

    [Fact]
    public void DefaultOutcomeClear_IsTreatedAsFailure()
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        var announcements = new List<string>();
        coordinator.AnnouncementRequested += (_, message) => announcements.Add(message);
        coordinator.TryStartWinContainersUpdate("1.2.3", portable: false);
        coordinator.AppUpdateStatus = "Update install failed: detail";
        announcements.Clear();

        coordinator.ClearUpdateActivity(default);

        announcements.Should().Equal("WinContainers update failed.");
        coordinator.Current.IsUpdateActive.Should().BeFalse();
    }

    [Theory]
    [InlineData(true, "WSLC update finished.")]
    [InlineData(false, "WinContainers update finished.")]
    public void CompletedClear_WithoutTerminalStatusUsesGenericFallbackNotStaleOrActiveCopy(
        bool wslc,
        string expectedAnnouncement)
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        var announcements = new List<string>();
        coordinator.AnnouncementRequested += (_, message) => announcements.Add(message);
        coordinator.AppUpdateStatus = "stale status from before the update";
        if (wslc)
        {
            coordinator.TryStartWslcUpdate("2.0.1");
        }
        else
        {
            coordinator.TryStartWinContainersUpdate("1.2.3", portable: false);
        }

        announcements.Clear();
        coordinator.ClearUpdateActivity(UpdateOutcome.Completed);

        announcements.Should().Equal(expectedAnnouncement);
    }

    [Fact]
    public void ClearWhenIdle_DoesNotNotify()
    {
        var coordinator = new UpdateStateCoordinator<string, string>();
        var stateChanges = 0;
        var announcements = 0;
        coordinator.StateChanged += (_, _) => stateChanges++;
        coordinator.AnnouncementRequested += (_, _) => announcements++;

        coordinator.ClearUpdateActivity(UpdateOutcome.Completed);
        coordinator.ClearUpdateActivity(UpdateOutcome.Failed);

        stateChanges.Should().Be(0);
        announcements.Should().Be(0);
    }

    [Fact]
    public void SectionSetters_PublishCoherentSnapshotAndNotifyOnlyOnChange()
    {
        var dispatcher = new RecordingDispatcher();
        var coordinator = new UpdateStateCoordinator<string, string>(dispatcher.Post);
        var stateChanges = 0;
        coordinator.StateChanged += (_, _) => stateChanges++;

        coordinator.IsCheckingAppUpdate = true;
        dispatcher.Drain();
        stateChanges.Should().Be(1);
        coordinator.IsCheckingAppUpdate = true;
        dispatcher.Pending.Should().BeEmpty();
        stateChanges.Should().Be(1);

        coordinator.AvailableAppUpdate = "app-payload";
        coordinator.AppUpdateAvailable = true;
        coordinator.AppUpdateStatus = "WinContainers 1.2.3 is available.";
        dispatcher.Drain();
        coordinator.AvailableAppUpdate.Should().Be("app-payload");
        coordinator.Current.AppUpdateAvailable.Should().BeTrue();
        coordinator.Current.AppUpdateStatus.Should().Be("WinContainers 1.2.3 is available.");

        coordinator.IsCheckingAppUpdate = false;
        coordinator.IsCheckingWslcUpdate = true;
        coordinator.AvailableWslcUpdate = "wslc-payload";
        coordinator.WslcUpdateAvailable = true;
        coordinator.WslcUpdateStatus = "WSLC 2.0.1 is available.";
        dispatcher.Drain();
        coordinator.AvailableWslcUpdate.Should().Be("wslc-payload");

        var state = coordinator.Current;
        state.IsCheckingAppUpdate.Should().BeFalse();
        state.AppUpdateAvailable.Should().BeTrue();
        state.IsCheckingWslcUpdate.Should().BeTrue();
        state.WslcUpdateAvailable.Should().BeTrue();
        state.WslcUpdateStatus.Should().Be("WSLC 2.0.1 is available.");
        state.IsUpdateActive.Should().BeFalse();
    }

    private sealed class RecordingDispatcher
    {
        public List<Action> Pending { get; } = [];

        public void Post(Action action) => Pending.Add(action);

        public void Drain()
        {
            while (Pending.Count > 0)
            {
                var action = Pending[0];
                Pending.RemoveAt(0);
                action();
            }
        }
    }
}

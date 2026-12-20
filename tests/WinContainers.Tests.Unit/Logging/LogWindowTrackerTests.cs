using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogWindowTrackerTests
{
    private static readonly LogSource ContainerSource = LogSource.Container("c1");
    private static readonly LogSource OtherSource = LogSource.Container("c2");

    [Fact]
    public void NewTracker_HasNoWindows_AndClosingTheMainWindowExits()
    {
        var tracker = new LogWindowTracker();

        tracker.HasOpenWindows.Should().BeFalse();
        tracker.OpenCount.Should().Be(0);
        tracker.DecideMainWindowClose().Should().Be(MainWindowCloseAction.Exit);
    }

    [Fact]
    public void Register_OpensOneWindowPerSource_AndHidesTheMainWindow()
    {
        var tracker = new LogWindowTracker();

        tracker.TryRegister(ContainerSource).Should().BeTrue();

        tracker.HasOpenWindows.Should().BeTrue();
        tracker.OpenCount.Should().Be(1);
        tracker.IsOpen(ContainerSource).Should().BeTrue();
        tracker.DecideMainWindowClose().Should().Be(MainWindowCloseAction.Hide);
    }

    [Fact]
    public void Register_IsIdempotentForTheSameSource()
    {
        var tracker = new LogWindowTracker();
        tracker.TryRegister(ContainerSource).Should().BeTrue();

        tracker.TryRegister(ContainerSource).Should().BeFalse();

        tracker.OpenCount.Should().Be(1);
    }

    [Fact]
    public void Unregister_ClosesTheWindow_AndRestoresNormalExit()
    {
        var tracker = new LogWindowTracker();
        tracker.TryRegister(ContainerSource);

        tracker.Unregister(ContainerSource).Should().BeTrue();

        tracker.HasOpenWindows.Should().BeFalse();
        tracker.IsOpen(ContainerSource).Should().BeFalse();
        tracker.DecideMainWindowClose().Should().Be(MainWindowCloseAction.Exit);
    }

    [Fact]
    public void Unregister_UnknownSource_ReportsNoChange()
    {
        var tracker = new LogWindowTracker();

        tracker.Unregister(ContainerSource).Should().BeFalse();
    }

    [Fact]
    public void LastWindowClosed_IsRaisedOnlyWhenTheFinalWindowCloses()
    {
        var tracker = new LogWindowTracker();
        var raised = 0;
        tracker.LastWindowClosed += (_, _) => raised++;
        tracker.TryRegister(ContainerSource);
        tracker.TryRegister(OtherSource);

        tracker.Unregister(ContainerSource).Should().BeTrue();
        raised.Should().Be(0, "another Log Window is still open");

        tracker.Unregister(OtherSource).Should().BeTrue();
        raised.Should().Be(1);
    }

    [Fact]
    public void OpenChanged_IsRaisedOnRegisterAndUnregister()
    {
        var tracker = new LogWindowTracker();
        var changes = 0;
        tracker.OpenChanged += (_, _) => changes++;

        tracker.TryRegister(ContainerSource);
        tracker.TryRegister(ContainerSource);
        tracker.Unregister(ContainerSource);

        changes.Should().Be(2, "a duplicate register changes nothing");
    }

    [Fact]
    public void OpenSources_IsASnapshotOfTheOpenWindows()
    {
        var tracker = new LogWindowTracker();
        tracker.TryRegister(ContainerSource);
        tracker.TryRegister(OtherSource);

        tracker.OpenSources.Should().BeEquivalentTo([ContainerSource, OtherSource]);

        tracker.Unregister(ContainerSource);

        tracker.OpenSources.Should().BeEquivalentTo([OtherSource]);
    }
}

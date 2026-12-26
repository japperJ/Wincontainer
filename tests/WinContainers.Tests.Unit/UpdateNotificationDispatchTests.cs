using FluentAssertions;
using WinContainers.Core;

namespace WinContainers.Tests.Unit;

public sealed class UpdateNotificationDispatchTests
{
    [Fact]
    public void Deliver_WhenCallerHasThreadAccess_RunsInlineWithoutEnqueueing()
    {
        var ran = false;
        var enqueueCalls = 0;

        var delivered = UpdateNotificationDispatch.Deliver(
            hasThreadAccess: true,
            enqueue: _ =>
            {
                enqueueCalls++;
                return true;
            },
            () => ran = true);

        delivered.Should().BeTrue();
        ran.Should().BeTrue();
        enqueueCalls.Should().Be(0);
    }

    [Fact]
    public void Deliver_OnBackgroundThread_EnqueuesAndRunsOnlyWhenTheQueuePumps()
    {
        var ran = false;
        Action? queued = null;

        var delivered = UpdateNotificationDispatch.Deliver(
            hasThreadAccess: false,
            enqueue: action =>
            {
                queued = action;
                return true;
            },
            () => ran = true);

        delivered.Should().BeTrue();
        ran.Should().BeFalse();
        queued.Should().NotBeNull();
        queued!();
        ran.Should().BeTrue();
    }

    [Fact]
    public void Deliver_WhenEnqueueFails_ReportsDroppedWithoutRunningTheAction()
    {
        var ran = false;
        var dropped = 0;

        var delivered = UpdateNotificationDispatch.Deliver(
            hasThreadAccess: false,
            enqueue: _ => false,
            () => ran = true,
            () => dropped++);

        delivered.Should().BeFalse();
        ran.Should().BeFalse();
        dropped.Should().Be(1);
    }

    [Fact]
    public void Deliver_WithoutADispatcher_RunsInlineAsHeadlessFallback()
    {
        var ran = false;

        var delivered = UpdateNotificationDispatch.Deliver(
            hasThreadAccess: false,
            enqueue: null,
            () => ran = true);

        delivered.Should().BeTrue();
        ran.Should().BeTrue();
    }

    [Fact]
    public void Deliver_WithNullAction_Throws()
    {
        var deliver = () => UpdateNotificationDispatch.Deliver(true, null, null!);

        deliver.Should().Throw<ArgumentNullException>();
    }
}

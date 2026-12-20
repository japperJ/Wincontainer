using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

/// <summary>
/// Guards the per-view tailing state: an explicit pause, auto-scroll that suspends when the
/// user scrolls away from the end, and resume when they return.
/// </summary>
public sealed class LogTailStateTests
{
    [Fact]
    public void FreshState_FollowsTheEnd()
    {
        var state = new LogTailState();

        state.IsPaused.Should().BeFalse();
        state.ShouldAutoScroll.Should().BeTrue();
    }

    [Fact]
    public void ScrollingUp_SuspendsAutoScroll()
    {
        var state = new LogTailState();

        state.OnUserScrolled(atBottom: false).Should().BeFalse();
        state.ShouldAutoScroll.Should().BeFalse();
        state.IsPinnedToBottom.Should().BeFalse();
    }

    [Fact]
    public void ScrollingBackToTheBottom_ResumesAutoScroll()
    {
        var state = new LogTailState();
        state.OnUserScrolled(atBottom: false);

        state.OnUserScrolled(atBottom: true).Should().BeTrue();
        state.ShouldAutoScroll.Should().BeTrue();
    }

    [Fact]
    public void Pause_StopsTailing_AndScrollingDoesNotResumeIt()
    {
        var state = new LogTailState();
        state.Pause();

        state.IsPaused.Should().BeTrue();
        state.ShouldAutoScroll.Should().BeFalse();

        state.OnUserScrolled(atBottom: true);

        state.ShouldAutoScroll.Should().BeFalse("an explicit pause outranks the scroll position");
    }

    [Fact]
    public void Resume_RePinsToTheEnd()
    {
        var state = new LogTailState();
        state.Pause();
        state.OnUserScrolled(atBottom: false);

        state.Resume();

        state.IsPaused.Should().BeFalse();
        state.ShouldAutoScroll.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1000, 1000, true)]
    [InlineData(1000, 990, true)]
    [InlineData(1000, 500, false)]
    public void IsAtBottom_UsesTheScrollableRangeAndThreshold(
        double scrollableHeight,
        double verticalOffset,
        bool expected)
    {
        LogTailState.IsAtBottom(verticalOffset, scrollableHeight).Should().Be(expected);
    }
}

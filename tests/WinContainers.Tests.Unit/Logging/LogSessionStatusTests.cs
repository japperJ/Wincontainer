using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogSessionStatusTests
{
    [Theory]
    [InlineData(LogConnectionState.Streaming, true)]
    [InlineData(LogConnectionState.Reconnecting, true)]
    [InlineData(LogConnectionState.Polling, true)]
    [InlineData(LogConnectionState.Failed, false)]
    [InlineData(LogConnectionState.Stopped, false)]
    public void IsActive_IsTrueOnlyWhileTheSessionIsTryingToRead(LogConnectionState state, bool expected)
    {
        new LogSessionStatus(state).IsActive.Should().Be(expected);
    }

    [Fact]
    public void Stopped_HasNoMessageOrRetry()
    {
        LogSessionStatus.Stopped.State.Should().Be(LogConnectionState.Stopped);
        LogSessionStatus.Stopped.CanRetry.Should().BeFalse();
        LogSessionStatus.Stopped.Message.Should().BeNull();
    }

    [Fact]
    public void Status_ComparesByValue()
    {
        var first = new LogSessionStatus(LogConnectionState.Reconnecting, Attempt: 2, Message: "boom", CanRetry: true);
        var second = new LogSessionStatus(LogConnectionState.Reconnecting, Attempt: 2, Message: "boom", CanRetry: true);

        first.Should().Be(second);
        first.Should().NotBe(second with { Attempt = 3 });
    }
}

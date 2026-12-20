using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogSourceAvailabilityTests
{
    [Theory]
    [InlineData("Container 'c1' not found.\nError code: WSLC_E_CONTAINER_NOT_FOUND", true)]
    [InlineData("wslc error (1): Error: no such container: c1", true)]
    [InlineData("Container 'c1' no longer exists.", true)]
    [InlineData("wslc error (1): the runtime is unavailable", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsMissingContainerMessage_DetectsRemovedContainerText(string? message, bool expected) =>
        LogSourceAvailability.IsMissingContainerMessage(message).Should().Be(expected);
}

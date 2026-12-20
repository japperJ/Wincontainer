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

    [Theory]
    [InlineData("wslc error (1): Container 'c1' not found.", true)]
    [InlineData("wslc error (-1): wslc.exe was not found.", true)]
    [InlineData("no such container", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRuntimeFailureMessage_MatchesOnlyWslcErrorPrefix(string? message, bool expected) =>
        LogSourceAvailability.IsRuntimeFailureMessage(message).Should().Be(expected);
}

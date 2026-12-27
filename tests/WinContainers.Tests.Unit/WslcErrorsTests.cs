using FluentAssertions;
using WinContainers.Core;

namespace WinContainers.Tests.Unit;

public sealed class WslcErrorsTests
{
    [Theory]
    [InlineData("wslc error (1): container failed", true)]
    [InlineData("  wslc error (-1): could not start process", true)]
    [InlineData("Validation error: A container id or name is required.", true)]
    [InlineData("  validation error: invalid value", true)]
    [InlineData("Error: another failure format", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsError_ShouldClassifyDriverAndValidationFailures(string? output, bool expected)
    {
        WslcErrors.IsError(output).Should().Be(expected);
    }

    [Fact]
    public void AppCallers_ShouldUseSharedErrorClassifier()
    {
        var images = AppSource.Read("ViewModels/ImagesViewModel.cs");
        images.Should().Contain("WslcErrors.IsError(output)");
        images.Should().NotContain("StartsWith(\"wslc error");

        var containers = AppSource.Read("ViewModels/ContainersViewModel.cs");
        containers.Should().Contain("WslcErrors.IsError(output)");
        containers.Should().NotContain("StartsWith(\"wslc error");
    }
}

using FluentAssertions;
using WinContainers.Core;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class ImageBuildFailureKindsTests
{
    [Fact]
    public void All_ShouldContainExactlyCanonicalFailureKinds()
    {
        ImageBuildFailureKinds.All.Should().BeEquivalentTo(new[]
        {
            ImageBuildFailureKinds.BuildFailed,
            ImageBuildFailureKinds.PolicyBlocked,
            ImageBuildFailureKinds.Timeout
        });
        ImageBuildFailureKinds.All.Should().HaveCount(3);
    }

    [Theory]
    [InlineData(ImageBuildFailureKinds.BuildFailed)]
    [InlineData(ImageBuildFailureKinds.PolicyBlocked)]
    [InlineData(ImageBuildFailureKinds.Timeout)]
    public void TryParse_ShouldAcceptCanonicalFailureKinds(string value)
    {
        ImageBuildFailureKinds.TryParse(value, out var parsed).Should().BeTrue();
        parsed.Should().Be(value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown")]
    [InlineData("POLICY_BLOCKED")]
    public void TryParse_ShouldRejectNonCanonicalValues(string? value)
    {
        ImageBuildFailureKinds.TryParse(value, out var parsed).Should().BeFalse();
        parsed.Should().BeNull();
    }

    [Fact]
    public void TimeoutGuidance_ShouldDeriveWordingFromTimeoutMinutes()
    {
        ImageBuildFailureGuidance.Timeout.Should().Contain(
            $"after {ImageBuildFailureGuidance.TimeoutMinutes} minutes");
    }
}

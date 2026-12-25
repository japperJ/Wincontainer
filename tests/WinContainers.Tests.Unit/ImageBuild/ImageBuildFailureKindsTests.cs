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
        ImageBuildFailureGuidance.TimeoutDialog.Should().StartWith(ImageBuildFailureGuidance.Timeout);
    }

    [Theory]
    [InlineData(ImageBuildFailureKinds.PolicyBlocked, "Blocked by policy", "Image build blocked by policy", false)]
    [InlineData(ImageBuildFailureKinds.Timeout, "Build timed out", "Image build timed out", false)]
    [InlineData(ImageBuildFailureKinds.BuildFailed, "Build failed", "Image build failed", true)]
    [InlineData(null, "Build failed", "Image build failed", true)]
    [InlineData("unknown", "Build failed", "Image build failed", true)]
    public void Describe_ShouldMapFailureKindsToSingleDescriptor(
        string? failureKind,
        string dialogTitle,
        string summaryPrefix,
        bool useExitCodeMessage)
    {
        var descriptor = ImageBuildFailureKinds.Describe(failureKind);

        descriptor.DialogTitle.Should().Be(dialogTitle);
        descriptor.SummaryPrefix.Should().Be(summaryPrefix);
        descriptor.UseExitCodeMessage.Should().Be(useExitCodeMessage);
    }
}

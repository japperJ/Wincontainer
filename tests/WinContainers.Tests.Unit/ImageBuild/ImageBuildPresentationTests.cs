using FluentAssertions;
using WinContainers.Core;
using WinContainers_App.Services;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class ImageBuildPresentationTests
{
    [Fact]
    public void FormatOutputPaneSummary_ShouldBeValueFreeOnSuccess()
    {
        var result = new ImageBuildResult(
            Success: true,
            Tag: "myapp:latest",
            Output: "RUN echo super-secret-value",
            Truncated: false,
            ExitCode: 0);

        var summary = ImageBuildPresentation.FormatOutputPaneSummary(result);

        summary.Should().Be("Built image myapp:latest");
        summary.Should().NotContain("super-secret-value");
    }

    [Theory]
    [InlineData(ImageBuildFailureKinds.BuildFailed, 3, "Image build failed for myapp:latest (exit code 3)")]
    [InlineData(ImageBuildFailureKinds.Timeout, -1, "Image build timed out for myapp:latest")]
    [InlineData(ImageBuildFailureKinds.PolicyBlocked, 1, "Image build blocked by policy for myapp:latest")]
    public void FormatOutputPaneSummary_ShouldClassifyFailuresWithoutOutput(
        string failureKind,
        int exitCode,
        string expected)
    {
        var result = new ImageBuildResult(
            Success: false,
            Tag: "myapp:latest",
            Output: "RUN echo super-secret-value",
            Truncated: false,
            ExitCode: exitCode,
            FailureKind: failureKind);

        ImageBuildPresentation.FormatOutputPaneSummary(result).Should().Be(expected);
        ImageBuildPresentation.FormatOutputPaneSummary("myapp:latest", failureKind)
            .Should().NotContain("super-secret-value");
    }

    [Fact]
    public void FormatOutputPaneSummary_ShouldSummarizeClientFailureWithoutOutput()
    {
        const string secret = "super-secret-value";

        var summary = ImageBuildPresentation.FormatOutputPaneSummary("myapp:latest", failureKind: null);

        summary.Should().Be("Image build failed for myapp:latest");
        summary.Should().NotContain(secret);
        ImageBuildPresentation.FormatOutputPaneSummary("myapp:latest", ImageBuildFailureKinds.PolicyBlocked)
            .Should().Be("Image build blocked by policy for myapp:latest");
    }

    [Fact]
    public void FormatCancelledSummary_ShouldBeValueFree()
    {
        var summary = ImageBuildPresentation.FormatCancelledSummary("myapp:latest");

        summary.Should().Be("Image build cancelled for myapp:latest");
        summary.Should().NotContain("super-secret-value");
    }

    [Fact]
    public void FormatDialogError_ShouldProvideClearMessagesForFailureKinds()
    {
        var success = new ImageBuildResult(true, "app:latest", "output", false, 0);
        ImageBuildPresentation.FormatDialogError(success).Should().BeNull();
        ImageBuildPresentation.FormatDialogErrorTitle(null).Should().BeNull();

        var policy = new ImageBuildResult(
            false, "app:latest", "redacted output", false, 1, ImageBuildFailureKinds.PolicyBlocked);
        ImageBuildPresentation.FormatDialogError(policy)
            .Should().Contain("WSLContainerRegistryAllowlist")
            .And.Contain("allowlisted base image");
        ImageBuildPresentation.FormatDialogErrorTitle(policy.FailureKind).Should().Be("Blocked by policy");

        var timeout = new ImageBuildResult(
            false, "app:latest", "partial output", true, -1, ImageBuildFailureKinds.Timeout);
        ImageBuildPresentation.FormatDialogError(timeout)
            .Should().Contain("timed out");
        ImageBuildPresentation.FormatDialogErrorTitle(timeout.FailureKind).Should().Be("Build timed out");

        var failed = new ImageBuildResult(
            false, "app:latest", "error output", false, 9, ImageBuildFailureKinds.BuildFailed);
        ImageBuildPresentation.FormatDialogError(failed)
            .Should().Contain("failed")
            .And.Contain("9");
        ImageBuildPresentation.FormatDialogErrorTitle(failed.FailureKind).Should().Be("Build failed");
    }

    [Fact]
    public void FormatDialogOutput_ShouldIncludeTruncationNotice()
    {
        var result = new ImageBuildResult(
            Success: true,
            Tag: "app:latest",
            Output: "tail output",
            Truncated: true,
            ExitCode: 0);

        var output = ImageBuildPresentation.FormatDialogOutput(result);

        output.Should().Contain("truncated");
        output.Should().EndWith("tail output");
    }

    [Fact]
    public void TimeoutDialogWording_ShouldBuildOnSharedTimeoutGuidance()
    {
        ImageBuildPresentation.TimeoutDialog.Should().StartWith(ImageBuildFailureGuidance.Timeout);
    }

    [Theory]
    [InlineData(ImageBuildFailureKinds.PolicyBlocked, "Blocked by policy", "Image build blocked by policy", false)]
    [InlineData(ImageBuildFailureKinds.Timeout, "Build timed out", "Image build timed out", false)]
    [InlineData(ImageBuildFailureKinds.BuildFailed, "Build failed", "Image build failed", true)]
    [InlineData(null, "Build failed", "Image build failed", true)]
    [InlineData("unknown", "Build failed", "Image build failed", true)]
    public void DescribeFailure_ShouldMapFailureKindsToSingleDescriptor(
        string? failureKind,
        string dialogTitle,
        string summaryPrefix,
        bool useExitCodeMessage)
    {
        var descriptor = ImageBuildPresentation.DescribeFailure(failureKind);

        descriptor.DialogTitle.Should().Be(dialogTitle);
        descriptor.SummaryPrefix.Should().Be(summaryPrefix);
        descriptor.UseExitCodeMessage.Should().Be(useExitCodeMessage);
    }
}

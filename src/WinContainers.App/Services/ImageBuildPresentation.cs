using WinContainers.Core;

namespace WinContainers_App.Services;

/// <summary>
/// Value-free presentation formatting and dialog wording for the Images page Build from
/// Dockerfile dialog and the Output Pane. Build Arguments values stay in the request and are
/// never included here.
/// </summary>
public static class ImageBuildPresentation
{
    public const string OutputTruncatedNotice = "(output truncated to the last 256 KiB)";

    public static readonly string TimeoutDialog =
        ImageBuildFailureGuidance.Timeout + " Partial output is shown below.";

    public static string FormatOutputPaneSummary(ImageBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Success
            ? $"Built image {result.Tag}"
            : FormatFailureSummary(result.Tag, result.FailureKind, result.ExitCode);
    }

    public static string FormatOutputPaneSummary(string tag, string? failureKind) =>
        FormatFailureSummary(tag, failureKind, exitCode: null);

    public static string FormatCancelledSummary(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return $"Image build cancelled for {tag}";
    }

    public static string? FormatDialogError(ImageBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Success)
            return null;

        return DescribeFailure(result.FailureKind).FormatDialogMessage(result.ExitCode);
    }

    public static string? FormatDialogErrorTitle(string? failureKind) =>
        failureKind is null ? null : DescribeFailure(failureKind).DialogTitle;

    public static string FormatDialogOutput(ImageBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.Truncated)
            return result.Output;

        var notice = OutputTruncatedNotice;
        return string.IsNullOrEmpty(result.Output)
            ? notice
            : $"{notice}\n{result.Output}";
    }

    /// <summary>
    /// Maps a failure kind to the single dialog/summary wording used by the UI for that kind.
    /// </summary>
    public static ImageBuildFailureDescriptor DescribeFailure(string? failureKind) => failureKind switch
    {
        ImageBuildFailureKinds.PolicyBlocked => new ImageBuildFailureDescriptor(
            DialogTitle: "Blocked by policy",
            SummaryPrefix: "Image build blocked by policy",
            Guidance: ImageBuildFailureGuidance.PolicyBlocked),
        ImageBuildFailureKinds.Timeout => new ImageBuildFailureDescriptor(
            DialogTitle: "Build timed out",
            SummaryPrefix: "Image build timed out",
            Guidance: TimeoutDialog),
        _ => new ImageBuildFailureDescriptor(
            DialogTitle: "Build failed",
            SummaryPrefix: "Image build failed",
            Guidance: string.Empty,
            UseExitCodeMessage: true)
    };

    private static string FormatFailureSummary(string tag, string? failureKind, int? exitCode)
    {
        var descriptor = DescribeFailure(failureKind);
        var summary = $"{descriptor.SummaryPrefix} for {tag}";
        return exitCode is not null && descriptor.UseExitCodeMessage
            ? $"{summary} (exit code {exitCode.Value})"
            : summary;
    }
}

public sealed record ImageBuildFailureDescriptor(
    string DialogTitle,
    string SummaryPrefix,
    string Guidance,
    bool UseExitCodeMessage = false)
{
    public string FormatDialogMessage(int exitCode) =>
        UseExitCodeMessage
            ? $"The image build failed with exit code {exitCode}. See the output below for details."
            : Guidance;
}

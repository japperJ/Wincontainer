namespace WinContainers.Core;

/// <summary>
/// Value-free presentation formatting for the Images page Build from Dockerfile dialog and the
/// Output Pane. Build Arguments values stay in the request and are never included here.
/// </summary>
public static class ImageBuildPresentation
{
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

        return ImageBuildFailureKinds.Describe(result.FailureKind).FormatDialogMessage(result.ExitCode);
    }

    public static string? FormatDialogErrorTitle(string? failureKind) =>
        failureKind is null ? null : ImageBuildFailureKinds.Describe(failureKind).DialogTitle;

    public static string FormatDialogOutput(ImageBuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.Truncated)
            return result.Output;

        var notice = ImageBuildFailureGuidance.OutputTruncatedNotice;
        return string.IsNullOrEmpty(result.Output)
            ? notice
            : $"{notice}\n{result.Output}";
    }

    private static string FormatFailureSummary(string tag, string? failureKind, int? exitCode)
    {
        var descriptor = ImageBuildFailureKinds.Describe(failureKind);
        var summary = $"{descriptor.SummaryPrefix} for {tag}";
        return exitCode is not null && descriptor.UseExitCodeMessage
            ? $"{summary} (exit code {exitCode.Value})"
            : summary;
    }
}

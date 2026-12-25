using WinContainers.Core;
using WinContainers.Core.Compose;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Single source for Compose build review rows and messages. Path validation is recomputed
/// from the stored Desired Configuration on every review so a previously invalid path can
/// unblock once it becomes valid, and stale persisted path diagnostics are ignored.
/// </summary>
internal static class ComposeBuildReview
{
    public const string UnsupportedSettingsMessage =
        "Service build configuration has unsupported settings that must be removed before apply.";
    public const string InvalidPathsMessage =
        "Service build configuration has invalid paths that must be resolved before apply.";
    public const string UnsupportedOrInvalidPathsMessage =
        "Service build configuration has unsupported settings or invalid paths that must be resolved before apply.";
    public const string CapabilityBlockedMessage =
        "Image Build requires engine support for --file, --tag, --build-arg, --target, --label, --no-cache, and --pull; the installed wslc runtime does not report image_build support.";

    public static bool IsBuildOwnedRow(ComposeReviewRow row) =>
        ComposeBuildSettings.IsBuildSetting(row.Setting);

    public static bool IsRecomputableRow(ComposeReviewRow row) =>
        row.Setting is ComposeBuildSettings.Build or ComposeBuildSettings.Context or ComposeBuildSettings.Dockerfile;

    public static IReadOnlyList<ComposeReviewRow> BuildRows(
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        WslcCapabilities? capabilities)
    {
        if (service.Build is not { } build)
            return [];

        var rows = new List<ComposeReviewRow>();
        var storedUnsupported = desired.ReviewRows
            .Where(row => row.Service == service.Name
                && row.Outcome == ComposeReviewOutcome.Blocked
                && row.Setting.StartsWith(ComposeBuildSettings.Prefix, StringComparison.Ordinal)
                && row.Setting is not ComposeBuildSettings.Context and not ComposeBuildSettings.Dockerfile)
            .ToList();
        rows.AddRange(storedUnsupported);

        var pathValidation = ImageBuildService.ResolveBuildPaths(build.ContextPath, build.Dockerfile);
        foreach (var issue in pathValidation.Issues)
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                issue.Setting,
                ComposeReviewOutcome.Blocked,
                issue.Message));
        }

        var hasInvalidPaths = !pathValidation.IsValid;
        var hasUnsupportedSettings = storedUnsupported.Count > 0;
        if (hasInvalidPaths || hasUnsupportedSettings)
        {
            var summary = hasInvalidPaths && hasUnsupportedSettings
                ? UnsupportedOrInvalidPathsMessage
                : hasInvalidPaths
                    ? InvalidPathsMessage
                    : UnsupportedSettingsMessage;
            rows.Add(new ComposeReviewRow(
                service.Name,
                ComposeBuildSettings.Build,
                ComposeReviewOutcome.Blocked,
                summary));
            return rows;
        }

        if (capabilities is null)
            return rows;

        if (!capabilities.Supports(WslcCapabilityNames.ImageBuild))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                ComposeBuildSettings.Build,
                ComposeReviewOutcome.Blocked,
                CapabilityBlockedMessage));
            return rows;
        }

        rows.Add(new ComposeReviewRow(
            service.Name,
            ComposeBuildSettings.Build,
            ComposeReviewOutcome.Supported,
            FormatSupportedMessage(desired, service, build)));
        return rows;
    }

    public static IEnumerable<ComposeReviewRow> GetBlockingRows(ComposeDesiredConfiguration desired)
    {
        var buildServiceNames = desired.Services.Values
            .Where(service => service.Build is not null)
            .Select(service => service.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var row in desired.ReviewRows.Where(row =>
                     row.Outcome == ComposeReviewOutcome.Blocked
                     && (!IsBuildOwnedRow(row) || !buildServiceNames.Contains(row.Service))))
        {
            yield return row;
        }

        foreach (var service in desired.Services.Values.OrderBy(service => service.Name, StringComparer.Ordinal))
        {
            if (service.Build is null)
                continue;

            foreach (var row in BuildRows(desired, service, capabilities: null))
            {
                if (row.Outcome == ComposeReviewOutcome.Blocked)
                    yield return row;
            }
        }
    }

    private static string FormatSupportedMessage(
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        ImageBuildOptions build)
    {
        var image = string.IsNullOrWhiteSpace(service.Image)
            ? ComposeResourceNaming.DefaultBuildImage(desired.ProjectName, service.Name)
            : service.Image;
        var message = $"Image Build will produce image '{image}'.";
        if (!string.IsNullOrWhiteSpace(build.Target))
            message += $" Target stage: '{build.Target}'.";
        var argumentNames = build.BuildArgumentNames;
        if (argumentNames.Count > 0)
            message += $" Build Arguments configured: {string.Join(", ", argumentNames)}.";
        message += " Engine Image Build capability is available.";
        return message;
    }
}

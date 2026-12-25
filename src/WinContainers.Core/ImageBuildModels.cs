using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace WinContainers.Core;

/// <summary>
/// Shared build options for one Dockerfile Image Build. Building treats every Build Arguments
/// value as protected; only argument names may leave the runtime.
/// </summary>
public record ImageBuildOptions
{
    public string ContextPath { get; init; } = string.Empty;
    public string? Dockerfile { get; init; }
    public IReadOnlyDictionary<string, string>? BuildArgs { get; init; }
    public string? Target { get; init; }
    public IReadOnlyDictionary<string, string>? Labels { get; init; }
    public bool NoCache { get; init; }
    public bool Pull { get; init; }

    /// <summary>Build Argument names only; values are protected and never part of public payloads.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> BuildArgumentNames => BuildArgs is null
        ? []
        : BuildArgs.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList();

    /// <summary>Converts these options into a tagged Image Build request.</summary>
    public ImageBuildRequest ToImageBuildRequest(string tag) => new()
    {
        Tag = tag,
        ContextPath = ContextPath,
        Dockerfile = Dockerfile,
        BuildArgs = BuildArgs is { Count: > 0 }
            ? new Dictionary<string, string>(BuildArgs, StringComparer.Ordinal)
            : null,
        Target = Target,
        Labels = Labels is { Count: > 0 }
            ? new Dictionary<string, string>(Labels, StringComparer.Ordinal)
            : null,
        NoCache = NoCache,
        Pull = Pull
    };
}

/// <summary>
/// Typed input for one Dockerfile Image Build. Building treats every Build Arguments value as
/// protected; only argument names may leave the runtime.
/// </summary>
public sealed record ImageBuildRequest : ImageBuildOptions
{
    public string Tag { get; init; } = string.Empty;
}

/// <summary>Raw execution data returned by the typed driver build method.</summary>
public sealed record ImageBuildExecutionResult(
    int ExitCode,
    string Stdout,
    string Stderr,
    bool TimedOut);

/// <summary>
/// Classified outcome of an executed Image Build. Build Arguments values never appear in
/// <see cref="Output"/> because Runtime redacts exact value occurrences before returning.
/// </summary>
public sealed record ImageBuildResult(
    bool Success,
    string Tag,
    string Output,
    bool Truncated,
    int ExitCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? FailureKind = null);

public static class ImageBuildFailureGuidance
{
    public const int TimeoutMinutes = 30;
    public const string PolicyBlocked =
        "The image build was blocked by WSLC registry policy. Add the base image registry to "
        + "WSLContainerRegistryAllowlist or use an allowlisted base image.";
    public static readonly string Timeout =
        $"The image build timed out after {TimeoutMinutes} minutes and was stopped.";
    public static readonly string TimeoutDialog = Timeout + " Partial output is shown below.";
    public const string OutputTruncatedNotice = "(output truncated to the last 256 KiB)";
}

public static class ImageBuildFailureKinds
{
    public const string PolicyBlocked = "policy_blocked";
    public const string BuildFailed = "build_failed";
    public const string Timeout = "timeout";

    /// <summary>Canonical set of failure kinds emitted for an Image Build.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        PolicyBlocked,
        BuildFailed,
        Timeout
    };

    /// <summary>Attempts to parse a canonical Image Build failure kind.</summary>
    public static bool TryParse(string? value, [NotNullWhen(true)] out string? failureKind)
    {
        if (!string.IsNullOrWhiteSpace(value) && All.Contains(value))
        {
            failureKind = value;
            return true;
        }

        failureKind = null;
        return false;
    }

    /// <summary>
    /// Single descriptor for failure-kind wording so Runtime, UI, and output formatting agree.
    /// </summary>
    public static ImageBuildFailureDescriptor Describe(string? failureKind) => failureKind switch
    {
        PolicyBlocked => new ImageBuildFailureDescriptor(
            DialogTitle: "Blocked by policy",
            SummaryPrefix: "Image build blocked by policy",
            Guidance: ImageBuildFailureGuidance.PolicyBlocked),
        Timeout => new ImageBuildFailureDescriptor(
            DialogTitle: "Build timed out",
            SummaryPrefix: "Image build timed out",
            Guidance: ImageBuildFailureGuidance.TimeoutDialog),
        _ => new ImageBuildFailureDescriptor(
            DialogTitle: "Build failed",
            SummaryPrefix: "Image build failed",
            Guidance: string.Empty,
            UseExitCodeMessage: true)
    };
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

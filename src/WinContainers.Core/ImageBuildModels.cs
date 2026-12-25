using System.Text.Json.Serialization;

namespace WinContainers.Core;

/// <summary>
/// Typed input for one Dockerfile Image Build. Building treats every Build Arguments value as
/// protected; only argument names may leave the runtime.
/// </summary>
public sealed record ImageBuildRequest
{
    public string Tag { get; init; } = string.Empty;
    public string ContextPath { get; init; } = string.Empty;
    public string? Dockerfile { get; init; }
    public IReadOnlyDictionary<string, string>? BuildArgs { get; init; }
    public string? Target { get; init; }
    public IReadOnlyDictionary<string, string>? Labels { get; init; }
    public bool NoCache { get; init; }
    public bool Pull { get; init; }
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

public static class ImageBuildFailureKinds
{
    public const string PolicyBlocked = "policy_blocked";
    public const string BuildFailed = "build_failed";
    public const string Timeout = "timeout";
}

using System.Text.Json.Serialization;

namespace WinContainers.Core.Compose;

/// <summary>
/// Normalized per-service reconciliation classification produced by the shared planner.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ComposeServiceAction
{
    Keep,
    Configure,
    Start,
    Create,
    Recreate,
    Restart,
    Stop,
    Remove,
    Blocked
}

/// <summary>
/// One value-free plan entry. Reasons and identifiers never contain environment values,
/// volume paths, or other secret-bearing configuration.
/// </summary>
public sealed record ComposePlanEntry(
    string Service,
    ComposeServiceAction Action,
    string Reason,
    string? ContainerId = null,
    string? ContainerName = null,
    string? Image = null);

/// <summary>
/// Whole-graph preflight problem. Any issue makes the plan non-applicable and blocks
/// every destructive step of the operation.
/// </summary>
public sealed record ComposePreflightIssue(
    string Service,
    string Code,
    string Message);

public sealed record ComposeReconciliationPlan(
    string ProjectName,
    ComposeOperation Operation,
    string ConfigHash,
    IReadOnlyList<ComposePlanEntry> Entries,
    IReadOnlyList<ComposePreflightIssue> PreflightIssues)
{
    public bool HasBlockedEntries => Entries.Any(entry => entry.Action == ComposeServiceAction.Blocked);

    public bool HasBlocked => HasBlockedEntries || PreflightIssues.Count > 0;

    public bool CanApply => !HasBlocked;
}

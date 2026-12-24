using WinContainers.Core.Compose;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// The single Runtime review/apply façade for Compose Projects. REST, MCP, AI, and the Stacks
/// UI route through this contract so review and reconciliation semantics are shared.
/// </summary>
public interface IComposeProjectService
{
    Task<ComposeImportResult> ImportAsync(ComposeImportRequest request, CancellationToken ct = default);

    Task<ComposeReview?> ReviewAsync(string projectName, CancellationToken ct = default);

    Task<ComposeReview?> ReviewAsync(
        string projectName,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default);

    Task<ComposeReview?> ReviewAsync(
        string projectName,
        ComposeOperation operation,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default)
        => ReviewAsync(projectName, profiles, ct);

    /// <summary>
    /// Parses and reviews an import request without saving the project or mutating the runtime.
    /// Used by approval-gated import-and-apply flows.
    /// </summary>
    Task<ComposeImportResult> ReviewImportAsync(
        ComposeImportRequest request,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default)
        => ImportAsync(request, ct);

    /// <summary>
    /// Saves and applies a previously reviewed import only after the review token is validated.
    /// </summary>
    Task<ComposeApplyOutcome> ApplyImportAsync(
        ComposeImportRequest request,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default)
        => ApplyAsync(request.Name ?? string.Empty, ComposeOperation.Up, reviewToken, profiles, ct);

    void DiscardReview(string reviewToken)
    {
    }

    Task<ComposeReconciliationPlan?> PlanAsync(
        string projectName,
        ComposeOperation operation,
        CancellationToken ct = default);

    Task<ComposeApplyOutcome> ApplyAsync(
        string projectName,
        ComposeOperation operation,
        string? reviewToken,
        CancellationToken ct = default);

    Task<ComposeApplyOutcome> ApplyAsync(
        string projectName,
        ComposeOperation operation,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default);

    /// <summary>Stops project-owned containers from ownership labels; no review token required.</summary>
    Task<ComposeApplyOutcome> StopAsync(string projectName, CancellationToken ct = default);

    /// <summary>
    /// Explicit project removal: removes project-owned containers, created networks, and
    /// project-owned volumes only, then forgets the saved project. No review token required.
    /// </summary>
    Task<ComposeApplyOutcome> RemoveAsync(string projectName, CancellationToken ct = default);

    Task<ComposeProjectStatus?> GetStatusAsync(string projectName, CancellationToken ct = default);

    Task<IReadOnlyList<ComposeProjectStatus>> ListStatusAsync(CancellationToken ct = default);
}

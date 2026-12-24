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

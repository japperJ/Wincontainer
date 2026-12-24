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

    Task<ComposeProjectStatus?> GetStatusAsync(string projectName, CancellationToken ct = default);

    Task<IReadOnlyList<ComposeProjectStatus>> ListStatusAsync(CancellationToken ct = default);
}

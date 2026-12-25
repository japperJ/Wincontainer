using System.Security.Cryptography;
using WinContainers.Core.Compose;

namespace WinContainers.Runtime.Compose;

public enum ComposeReviewConsumeStatus
{
    Consumed,
    NotFound,
    Expired,
    ProjectMismatch,
    OperationMismatch,
    ConfigDrift,
    InventoryDrift,
    ImageDrift
}

public sealed record ComposeReviewConsumeResult(
    ComposeReviewConsumeStatus Status,
    ComposeReview? Review)
{
    public bool IsConsumed => Status == ComposeReviewConsumeStatus.Consumed;
}

public sealed record ComposeReviewCreateRequest(
    string ProjectName,
    string ConfigHash,
    IReadOnlyList<ComposeReviewRow> Rows,
    IReadOnlyList<ComposeServiceSummary> Services,
    ComposeEngineEvidence? Engine = null,
    ComposeInventoryEvidence? Inventory = null,
    string InventoryFingerprint = "",
    string ImageFingerprint = "",
    IReadOnlyList<string>? Profiles = null,
    ComposeReconciliationPlan? Plan = null,
    ComposeOperation Operation = ComposeOperation.Up);

public interface IComposeReviewStore
{
    ComposeReview Create(ComposeReviewCreateRequest request);

    ComposeReview Create(
        string projectName,
        string configHash,
        IReadOnlyList<ComposeReviewRow> rows,
        IReadOnlyList<ComposeServiceSummary> services,
        IReadOnlyList<string>? profiles = null,
        ComposeReconciliationPlan? plan = null);

    ComposeReviewConsumeResult Consume(
        string reviewToken,
        string projectName,
        string configHash,
        string? inventoryFingerprint = null,
        string? imageFingerprint = null,
        IReadOnlyList<string>? profiles = null,
        ComposeOperation? operation = null);

    void Discard(string reviewToken);
}

/// <summary>
/// In-memory Compatibility Review token store mirroring the template preview semantics:
/// project-scoped, single-use, and expiring after ten minutes. Consumption removes the token
/// before validation so every outcome (including expiry or drift) burns it.
/// </summary>
public sealed class ComposeReviewStore(TimeProvider timeProvider) : IComposeReviewStore
{
    public static readonly TimeSpan ReviewLifetime = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, ComposeReview> _reviews = new(StringComparer.Ordinal);

    public ComposeReview Create(ComposeReviewCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProjectName);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ConfigHash);

        lock (_gate)
        {
            var now = timeProvider.GetUtcNow();
            SweepExpired(now);
            var review = new ComposeReview(
                request.ProjectName,
                request.ConfigHash,
                GenerateToken(),
                now + ReviewLifetime,
                request.Rows.ToList(),
                request.Services.ToList())
            {
                Engine = request.Engine,
                Inventory = request.Inventory,
                InventoryFingerprint = request.InventoryFingerprint,
                ImageFingerprint = request.ImageFingerprint,
                Profiles = ComposeProfiles.NormalizeSelection(request.Profiles),
                Plan = request.Plan,
                Operation = request.Operation
            };
            _reviews[review.ReviewToken] = review;
            return review;
        }
    }

    public ComposeReview Create(
        string projectName,
        string configHash,
        IReadOnlyList<ComposeReviewRow> rows,
        IReadOnlyList<ComposeServiceSummary> services,
        IReadOnlyList<string>? profiles = null,
        ComposeReconciliationPlan? plan = null)
        => Create(new ComposeReviewCreateRequest(
            projectName,
            configHash,
            rows,
            services,
            Profiles: profiles,
            Plan: plan));

    public ComposeReviewConsumeResult Consume(
        string reviewToken,
        string projectName,
        string configHash,
        string? inventoryFingerprint = null,
        string? imageFingerprint = null,
        IReadOnlyList<string>? profiles = null,
        ComposeOperation? operation = null)
    {
        if (string.IsNullOrWhiteSpace(reviewToken))
            return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.NotFound, null);

        lock (_gate)
        {
            if (!_reviews.Remove(reviewToken, out var review))
                return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.NotFound, null);

            var now = timeProvider.GetUtcNow();
            if (now >= review.ExpiresAt)
                return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.Expired, null);

            if (!string.Equals(review.ProjectName, projectName, StringComparison.Ordinal))
                return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.ProjectMismatch, null);

            var requestedOperation = operation ?? ComposeOperation.Up;
            if (review.Operation != requestedOperation)
                return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.OperationMismatch, null);

            if (!string.Equals(review.ConfigHash, configHash, StringComparison.Ordinal)
                || !string.Equals(
                    ComposeProfiles.SelectionKey(review.Profiles),
                    ComposeProfiles.SelectionKey(profiles),
                    StringComparison.Ordinal))
            {
                return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.ConfigDrift, null);
            }

            if (inventoryFingerprint is not null
                && !string.IsNullOrEmpty(review.InventoryFingerprint)
                && !string.Equals(review.InventoryFingerprint, inventoryFingerprint, StringComparison.Ordinal))
                return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.InventoryDrift, null);

            if (imageFingerprint is not null
                && !string.IsNullOrEmpty(review.ImageFingerprint)
                && !string.Equals(review.ImageFingerprint, imageFingerprint, StringComparison.Ordinal))
                return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.ImageDrift, null);

            return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.Consumed, review);
        }
    }

    public void Discard(string reviewToken)
    {
        if (string.IsNullOrWhiteSpace(reviewToken))
            return;
        lock (_gate)
        {
            _reviews.Remove(reviewToken);
        }
    }

    private void SweepExpired(DateTimeOffset now)
    {
        var expired = _reviews
            .Where(pair => now >= pair.Value.ExpiresAt)
            .Select(pair => pair.Key)
            .ToList();
        foreach (var token in expired)
            _reviews.Remove(token);
    }

    private static string GenerateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
}

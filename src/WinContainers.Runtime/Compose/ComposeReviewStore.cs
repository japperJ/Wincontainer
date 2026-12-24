using System.Security.Cryptography;
using WinContainers.Core.Compose;

namespace WinContainers.Runtime.Compose;

public enum ComposeReviewConsumeStatus
{
    Consumed,
    NotFound,
    Expired,
    ProjectMismatch,
    ConfigDrift
}

public sealed record ComposeReviewConsumeResult(
    ComposeReviewConsumeStatus Status,
    ComposeReview? Review)
{
    public bool IsConsumed => Status == ComposeReviewConsumeStatus.Consumed;
}

public interface IComposeReviewStore
{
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
        IReadOnlyList<string>? profiles = null);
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

    public ComposeReview Create(
        string projectName,
        string configHash,
        IReadOnlyList<ComposeReviewRow> rows,
        IReadOnlyList<ComposeServiceSummary> services,
        IReadOnlyList<string>? profiles = null,
        ComposeReconciliationPlan? plan = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectName);
        ArgumentException.ThrowIfNullOrWhiteSpace(configHash);

        lock (_gate)
        {
            var now = timeProvider.GetUtcNow();
            SweepExpired(now);

            var token = GenerateToken();
            var expiresAt = now + ReviewLifetime;
            var normalizedProfiles = ComposeProfiles.NormalizeSelection(profiles);
            var review = new ComposeReview(
                projectName,
                configHash,
                token,
                expiresAt,
                rows.ToList(),
                services.ToList())
            {
                Profiles = normalizedProfiles,
                Plan = plan
            };
            _reviews[token] = review;
            return review;
        }
    }

    public ComposeReviewConsumeResult Consume(
        string reviewToken,
        string projectName,
        string configHash,
        IReadOnlyList<string>? profiles = null)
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

            if (!string.Equals(review.ConfigHash, configHash, StringComparison.Ordinal)
                || !string.Equals(
                    ComposeProfiles.SelectionKey(review.Profiles),
                    ComposeProfiles.SelectionKey(profiles),
                    StringComparison.Ordinal))
            {
                return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.ConfigDrift, null);
            }

            return new ComposeReviewConsumeResult(ComposeReviewConsumeStatus.Consumed, review);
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

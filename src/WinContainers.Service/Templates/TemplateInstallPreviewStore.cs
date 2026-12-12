using System.Security.Cryptography;

namespace WinContainers.Service.Templates;

public sealed record TemplateInstallPreviewCatalog(string Identity, string Revision);

public sealed record TemplateInstallPreviewPort(int Container, string Protocol, int? HostPort);

public sealed record TemplateInstallPreviewVolume(string Name, string ContainerPath);

public sealed record TemplateInstallPreviewService(
    string Name,
    string ContainerName,
    IReadOnlyList<TemplateInstallPreviewPort> Ports,
    IReadOnlyList<TemplateInstallPreviewVolume> Volumes,
    string? Network = null);

public sealed record TemplateInstallPreviewParameter(string Name, string Label, string Type, string Target, string Value);

public sealed record TemplateInstallPreviewSecret(string Name, string Label);

public sealed record TemplateInstallPreviewReadiness(string Kind, int? Port, string? Path, int? ExpectedStatus);

public sealed record TemplateInstallPreviewConflict(string Kind, string Resource, string Parameter, string Message);

public sealed record TemplateInstallPreviewWarning(string Code, string Message);

/// <summary>
/// Everything a preview needs except its identity and lifetime, which the store owns.
/// </summary>
public sealed record TemplateInstallPreviewRequest(
    string TemplateId,
    TemplateInstallPreviewCatalog Catalog,
    int SchemaVersion,
    string Image,
    TemplateInstallPreviewService Service,
    IReadOnlyList<TemplateInstallPreviewParameter> Parameters,
    IReadOnlyList<TemplateInstallPreviewSecret> Secrets,
    TemplateInstallPreviewReadiness Readiness,
    IReadOnlyList<TemplateInstallPreviewWarning> Warnings);

/// <summary>
/// An immutable, single-use Install Preview: the exact resolved installation proposed for a
/// specific catalog revision, with no secret value anywhere in it.
/// </summary>
public sealed record TemplateInstallPreview(
    string PreviewId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    string TemplateId,
    TemplateInstallPreviewCatalog Catalog,
    int SchemaVersion,
    string Image,
    string? ImageDigest,
    TemplateInstallPreviewService Service,
    IReadOnlyList<TemplateInstallPreviewParameter> Parameters,
    IReadOnlyList<TemplateInstallPreviewSecret> Secrets,
    TemplateInstallPreviewReadiness Readiness,
    IReadOnlyList<TemplateInstallPreviewWarning> Warnings);

public enum TemplateInstallPreviewConsumeStatus
{
    Consumed,
    NotFound,
    Expired,
    CatalogRevisionChanged,
}

public sealed record TemplateInstallPreviewConsumeResult(
    TemplateInstallPreviewConsumeStatus Status,
    TemplateInstallPreview? Preview)
{
    public bool IsConsumed => Status == TemplateInstallPreviewConsumeStatus.Consumed;
}

public interface ITemplateInstallPreviewStore
{
    TemplateInstallPreview Create(TemplateInstallPreviewRequest draft);

    /// <summary>
    /// Single-use retrieval: a preview is removed as soon as it is consumed, expired, or
    /// invalidated by catalog revision drift, so a caller can never install it twice.
    /// </summary>
    TemplateInstallPreviewConsumeResult Consume(string previewId, string catalogRevision);
}

/// <summary>
/// Process-local preview records. A preview ID is cryptographically random, expires after
/// ten minutes, and is only meaningful for the catalog revision that produced it.
/// </summary>
public sealed class TemplateInstallPreviewStore(TimeProvider timeProvider) : ITemplateInstallPreviewStore
{
    public static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();

    public TemplateInstallPreview Create(TemplateInstallPreviewRequest draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var createdAt = timeProvider.GetUtcNow();
        var previewId = GeneratePreviewId();
        var imageDigest = ExtractImageDigest(draft.Image);

        var preview = new TemplateInstallPreview(
            previewId,
            createdAt,
            createdAt + PreviewLifetime,
            draft.TemplateId,
            draft.Catalog,
            draft.SchemaVersion,
            draft.Image,
            imageDigest,
            draft.Service,
            draft.Parameters,
            draft.Secrets,
            draft.Readiness,
            draft.Warnings);

        lock (_gate)
        {
            SweepExpired(createdAt);
            _previews[previewId] = preview;
        }

        return preview;
    }

    public TemplateInstallPreviewConsumeResult Consume(string previewId, string catalogRevision)
    {
        if (string.IsNullOrWhiteSpace(previewId))
            return new TemplateInstallPreviewConsumeResult(TemplateInstallPreviewConsumeStatus.NotFound, null);

        lock (_gate)
        {
            if (!_previews.Remove(previewId, out var preview))
                return new TemplateInstallPreviewConsumeResult(TemplateInstallPreviewConsumeStatus.NotFound, null);

            if (timeProvider.GetUtcNow() >= preview.ExpiresAt)
                return new TemplateInstallPreviewConsumeResult(TemplateInstallPreviewConsumeStatus.Expired, null);

            if (!string.Equals(preview.Catalog.Revision, catalogRevision, StringComparison.Ordinal))
                return new TemplateInstallPreviewConsumeResult(TemplateInstallPreviewConsumeStatus.CatalogRevisionChanged, null);

            return new TemplateInstallPreviewConsumeResult(
                TemplateInstallPreviewConsumeStatus.Consumed,
                preview);
        }
    }

    private readonly Dictionary<string, TemplateInstallPreview> _previews = new(StringComparer.Ordinal);

    /// <summary>
    /// Drops previews whose lifetime has run out. Consume already removes its own entry, so this
    /// only matters for previews nobody ever installed: without it the store grows for the life
    /// of the process. Callers hold <see cref="_gate"/>.
    /// </summary>
    private void SweepExpired(DateTimeOffset now)
    {
        if (_previews.Count == 0)
            return;

        List<string>? expired = null;

        foreach (var (id, stored) in _previews)
        {
            if (now < stored.ExpiresAt)
                continue;

            expired ??= [];
            expired.Add(id);
        }

        if (expired is null)
            return;

        foreach (var id in expired)
            _previews.Remove(id);
    }

    private static string GeneratePreviewId()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

    private static string? ExtractImageDigest(string image)
    {
        var separator = image.IndexOf('@', StringComparison.Ordinal);
        return separator >= 0 && separator < image.Length - 1 ? image[(separator + 1)..] : null;
    }
}

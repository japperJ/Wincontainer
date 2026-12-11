using System.Text.Json;
using System.Text.Json.Serialization;
using WinContainers.Core.Templates;

namespace WinContainers.Service.Mcp;

/// <summary>
/// The normalized public contract returned by Template Discovery. These DTOs are built
/// explicitly so raw catalog definitions, Compose text, environment maps, host paths, and
/// credential values never reach an MCP client.
/// </summary>
public sealed record TemplateCatalogRef(string Identity, string Revision);

public sealed record TemplateVerificationView(string Status, string? Source);

public sealed record TemplateInstallabilityView(string Status, string Reason);

public sealed record TemplateSummaryView(
    string Id,
    string Name,
    string Description,
    string Category,
    TemplateVerificationView Verification,
    TemplateInstallabilityView Installability);

public sealed record TemplateDetailView(
    string Id,
    string Name,
    string Description,
    string Category,
    string? Website,
    IReadOnlyList<string> DocumentationUrls,
    TemplateVerificationView Verification,
    TemplateInstallabilityView Installability);

public sealed record TemplateSearchView(
    TemplateCatalogRef Catalog,
    string? Query,
    string? Category,
    int Count,
    IReadOnlyList<TemplateSummaryView> Templates);

public sealed record TemplateDetailResponse(
    TemplateCatalogRef Catalog,
    TemplateDetailView Template);

/// <summary>
/// The installability vocabulary shared by discovery responses. Nothing is installable
/// until the catalog publishes a versioned installable definition (#167).
/// </summary>
public static class TemplateInstallability
{
    public const string NotInstallableStatus = "not_installable";

    public const string NotInstallableReason =
        "The first-party catalog does not publish a versioned installable definition for this template yet, so it is available for discovery only.";
}

public static class TemplateDiscovery
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    public static TemplateSearchView Search(
        TemplateCatalogSnapshot snapshot,
        IReadOnlyDictionary<string, TemplateMetadataEntry> metadata,
        string? query,
        string? category)
    {
        var queryText = query?.Trim() ?? "";
        var categoryText = category?.Trim() ?? "";

        var matches = snapshot.Entries
            .Where(entry => categoryText.Length == 0
                || string.Equals(entry.Category, categoryText, StringComparison.OrdinalIgnoreCase))
            .Where(entry => queryText.Length == 0 || Matches(entry, queryText))
            .Select(entry => Summarize(entry, metadata))
            .ToArray();

        return new TemplateSearchView(
            new TemplateCatalogRef(snapshot.CatalogId, snapshot.Revision),
            BlankToNull(queryText),
            BlankToNull(categoryText),
            matches.Length,
            matches);
    }

    public static TemplateDetailResponse? Find(
        TemplateCatalogSnapshot snapshot,
        IReadOnlyDictionary<string, TemplateMetadataEntry> metadata,
        string templateId)
    {
        var entry = snapshot.Entries.FirstOrDefault(candidate =>
            string.Equals(TemplateIds.For(candidate), templateId, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            return null;

        metadata.TryGetValue(entry.Name, out var enrichment);

        return new TemplateDetailResponse(
            new TemplateCatalogRef(snapshot.CatalogId, snapshot.Revision),
            new TemplateDetailView(
                TemplateIds.For(entry),
                entry.Name,
                entry.Description,
                entry.Category,
                BlankToNull(entry.Website),
                enrichment?.DocumentationUrls
                    .Where(url => !string.IsNullOrWhiteSpace(url))
                    .ToArray()
                    ?? [],
                BuildVerification(enrichment),
                BuildInstallability()));
    }

    private static TemplateSummaryView Summarize(
        TemplateCatalogEntry entry,
        IReadOnlyDictionary<string, TemplateMetadataEntry> metadata)
    {
        metadata.TryGetValue(entry.Name, out var enrichment);

        return new TemplateSummaryView(
            TemplateIds.For(entry),
            entry.Name,
            entry.Description,
            entry.Category,
            BuildVerification(enrichment),
            BuildInstallability());
    }

    private static bool Matches(TemplateCatalogEntry entry, string query) =>
        Contains(entry.Name, query) || Contains(entry.Description, query) || Contains(entry.Category, query);

    private static bool Contains(string? value, string query) =>
        value is not null && value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static TemplateVerificationView BuildVerification(TemplateMetadataEntry? enrichment)
    {
        var status = enrichment?.Verification?.Status;
        var source = enrichment?.Verification?.Source;
        return new TemplateVerificationView(
            string.IsNullOrWhiteSpace(status) ? "unknown" : status,
            string.IsNullOrWhiteSpace(source) ? null : source);
    }

    private static TemplateInstallabilityView BuildInstallability() =>
        new(TemplateInstallability.NotInstallableStatus, TemplateInstallability.NotInstallableReason);

    private static string? BlankToNull(string value) => value.Length == 0 ? null : value;
}

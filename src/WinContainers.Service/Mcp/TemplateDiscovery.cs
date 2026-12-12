using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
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

public sealed record TemplateInstallPortView(int Container, string Protocol);

public sealed record TemplateInstallVolumeView(string Name, string ContainerPath);

public sealed record TemplateInstallServiceView(
    string Name,
    string ContainerName,
    string? Network,
    IReadOnlyList<TemplateInstallPortView> Ports,
    IReadOnlyList<TemplateInstallVolumeView> Volumes);

public sealed record TemplateInstallParameterView(
    string Name,
    string Label,
    string Type,
    string Target,
    bool Required,
    string? Default,
    int? MinLength,
    int? MaxLength,
    string? Pattern,
    int? Minimum,
    int? Maximum,
    int? ServicePort);

public sealed record TemplateReadinessView(string Kind, int? Port, string? Path, int? ExpectedStatus);

public sealed record TemplateAccessPortView(string Service, int? Host, int? Container, string Protocol, string? Url);

/// <summary>Declared access information: documentation URLs and how to reach the service.</summary>
public sealed record TemplateAccessView(IReadOnlyList<string> Urls, IReadOnlyList<TemplateAccessPortView> Ports);

/// <summary>
/// The declared, non-executable install metadata a client needs to preview an install:
/// schema-declared data only, never a secret value and never Compose text.
/// </summary>
public sealed record TemplateInstallView(
    int SchemaVersion,
    string Image,
    TemplateInstallServiceView Service,
    IReadOnlyList<TemplateInstallParameterView> Parameters,
    IReadOnlyList<string> RequiredSecrets,
    TemplateReadinessView Readiness);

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
    IReadOnlyList<string> SetupNotes,
    TemplateAccessView Access,
    TemplateVerificationView Verification,
    TemplateInstallabilityView Installability,
    TemplateInstallView? Install);

public sealed record TemplateSearchView(
    TemplateCatalogRef Catalog,
    string? Query,
    string? Category,
    int Count,
    IReadOnlyList<TemplateSummaryView> Templates);

public sealed record TemplateDetailResponse(
    TemplateCatalogRef Catalog,
    TemplateDetailView Template);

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
            .Select(entry => Summarize(snapshot, entry, metadata))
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
        var evaluation = TemplateInstallValidator.Evaluate(snapshot, entry);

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
                SetupNotes(enrichment),
                BuildAccess(enrichment),
                BuildVerification(enrichment),
                BuildInstallability(evaluation),
                BuildInstall(evaluation.Plan)));
    }

    private static TemplateSummaryView Summarize(
        TemplateCatalogSnapshot snapshot,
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
            BuildInstallability(TemplateInstallValidator.Evaluate(snapshot, entry)));
    }

    private static bool Matches(TemplateCatalogEntry entry, string query) =>
        Contains(entry.Name, query)
        || Contains(entry.Description, query)
        || Contains(entry.Category, query)
        || Contains(entry.Image, query);

    /// <summary>
    /// A note that states a credential is withheld rather than echoed. Setup Notes are free
    /// prose published by third parties, and they routinely spell out a literal demo password;
    /// discovery is answered over MCP, whose traffic is logged, and the credential they name is
    /// never the one an installation actually uses. The surrounding note is replaced whole so a
    /// half-scrubbed sentence cannot leak the value it was scrubbing.
    /// </summary>
    private static readonly Regex PublishedCredentialRegex = new(
        @"\b(?:[a-z0-9_]*password[a-z0-9_]*|passwd|pwd|[a-z0-9_]*secret[a-z0-9_]*|api[ _-]?key|access[ _-]?token|auth[ _-]?token)\b\s*(?:is\b|=|:|\u2192|->)\s*\S",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private const string RedactedSetupNote =
        "This note was withheld because it documented a credential inline. Any credential an "
        + "installation needs is supplied as an Install Parameter, not read from a template note.";

    private static string[] SetupNotes(TemplateMetadataEntry? enrichment) =>
        enrichment is null
            ? []
            : enrichment.SetupNotes
                .Where(note => !string.IsNullOrWhiteSpace(note))
                .Select(note => PublishedCredentialRegex.IsMatch(note) ? RedactedSetupNote : note)
                .ToArray();

    private static bool Contains(string? value, string query) =>
        value is not null && value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static TemplateAccessView BuildAccess(TemplateMetadataEntry? enrichment) =>
        new(
            enrichment?.Access.Urls.Where(url => !string.IsNullOrWhiteSpace(url)).ToArray() ?? [],
            enrichment?.Access.Ports
                .Select(port => new TemplateAccessPortView(
                    port.Service,
                    port.Host,
                    port.Container,
                    port.Protocol,
                    string.IsNullOrWhiteSpace(port.Url) ? null : port.Url))
                .ToArray()
                ?? []);

    private static TemplateVerificationView BuildVerification(TemplateMetadataEntry? enrichment)
    {
        var status = enrichment?.Verification?.Status;
        var source = enrichment?.Verification?.Source;
        return new TemplateVerificationView(
            string.IsNullOrWhiteSpace(status) ? "unknown" : status,
            string.IsNullOrWhiteSpace(source) ? null : source);
    }

    private static TemplateInstallabilityView BuildInstallability(TemplateInstallEvaluation evaluation) =>
        new(evaluation.Status, evaluation.Reason);

    private static TemplateInstallView? BuildInstall(TemplateInstallPlan? plan)
    {
        if (plan is null)
            return null;

        return new TemplateInstallView(
            plan.SchemaVersion,
            plan.Image,
            new TemplateInstallServiceView(
                plan.Service.Name,
                plan.Service.ContainerName,
                plan.Service.Network is { Length: > 0 } network ? network : null,
                plan.Service.Ports.Select(port => new TemplateInstallPortView(port.Container, port.Protocol)).ToArray(),
                plan.Service.Volumes.Select(volume => new TemplateInstallVolumeView(volume.Name, volume.ContainerPath)).ToArray()),
            plan.Parameters
                .Select(parameter => new TemplateInstallParameterView(
                    parameter.Name,
                    parameter.Label,
                    parameter.Type,
                    parameter.Target,
                    parameter.Required,
                    parameter.DefaultValue.Length == 0 ? null : parameter.DefaultValue,
                    parameter.MinLength,
                    parameter.MaxLength,
                    parameter.Pattern is { Length: > 0 } pattern ? pattern : null,
                    parameter.Minimum,
                    parameter.Maximum,
                    parameter.ServicePort))
                .ToArray(),
            plan.Secrets.Select(secret => secret.Name).ToArray(),
            new TemplateReadinessView(
                plan.Readiness.Kind,
                plan.Readiness.Port,
                plan.Readiness.Path is { Length: > 0 } path ? path : null,
                plan.Readiness.ExpectedStatus));
    }

    private static string? BlankToNull(string value) => value.Length == 0 ? null : value;
}

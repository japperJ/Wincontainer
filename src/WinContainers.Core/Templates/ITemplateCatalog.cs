namespace WinContainers.Core.Templates;

/// <summary>
/// The shared Template Catalog contract resolved in-process by both the desktop
/// application and the MCP service host.
/// </summary>
public interface ITemplateCatalog
{
    string CatalogIdentity { get; }

    TemplateCatalogSnapshot? CurrentSnapshot { get; }

    Task<TemplateCatalogSnapshot> GetCatalogAsync(CancellationToken cancellationToken = default);

    Task<TemplateCatalogSnapshot> RefreshAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> GetMetadataAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> RefreshMetadataAsync(CancellationToken cancellationToken = default);
}

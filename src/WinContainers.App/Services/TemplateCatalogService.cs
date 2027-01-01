using WinContainers.Core.Templates;
using WinContainers.Runtime.Compose;

namespace WinContainers_App.Services;

/// <summary>
/// Desktop adapter over the shared <see cref="ITemplateCatalog"/>. The template screen
/// keeps consuming this surface while the catalog itself is resolved in-process by the
/// same shared component the MCP service host uses.
/// </summary>
public sealed class TemplateCatalogService
{
    private readonly ITemplateCatalog _catalog;

    public TemplateCatalogService(ITemplateCatalog catalog)
    {
        _catalog = catalog;
    }

    public TemplateCatalogSnapshot? CurrentSnapshot => _catalog.CurrentSnapshot;

    public static bool RequiresComposeProject(string yaml)
        => !string.IsNullOrWhiteSpace(yaml) && ComposeFileParser.CountDeclaredServices(yaml) > 1;

    public async Task<List<TemplateCatalogEntry>> GetTemplatesAsync()
        => [.. (await _catalog.GetCatalogAsync()).Entries];

    public async Task<List<TemplateCatalogEntry>> RefreshAsync()
        => [.. (await _catalog.RefreshAsync()).Entries];

    public async Task<Dictionary<string, TemplateMetadataEntry>> GetMetadataAsync()
        => new(await _catalog.GetMetadataAsync());

    public async Task<Dictionary<string, TemplateMetadataEntry>> RefreshMetadataAsync()
        => new(await _catalog.RefreshMetadataAsync());
}

using WinContainers.Core.Templates;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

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
    {
        if (string.IsNullOrWhiteSpace(yaml))
            return false;

        var stream = new YamlStream();
        try
        {
            using var reader = new StringReader(yaml);
            stream.Load(reader);
        }
        catch (YamlException ex)
        {
            throw new FormatException(
                $"Invalid Compose YAML at line {ex.Start.Line}, column {ex.Start.Column}.", ex);
        }

        if (stream.Documents.Count != 1
            || stream.Documents[0].RootNode is not YamlMappingNode root
            || !root.Children.TryGetValue(new YamlScalarNode("services"), out var servicesNode)
            || servicesNode is not YamlMappingNode services
            || services.Children.Count == 0)
        {
            throw new FormatException("The template must contain one Compose document with a services mapping.");
        }

        return services.Children.Count > 1;
    }

    public async Task<List<TemplateCatalogEntry>> GetTemplatesAsync()
        => [.. (await _catalog.GetCatalogAsync()).Entries];

    public async Task<List<TemplateCatalogEntry>> RefreshAsync()
        => [.. (await _catalog.RefreshAsync()).Entries];

    public async Task<Dictionary<string, TemplateMetadataEntry>> GetMetadataAsync()
        => new(await _catalog.GetMetadataAsync());

    public async Task<Dictionary<string, TemplateMetadataEntry>> RefreshMetadataAsync()
        => new(await _catalog.RefreshMetadataAsync());
}

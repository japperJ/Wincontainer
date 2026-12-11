namespace WinContainers.Core.Templates;

public enum TemplateCatalogLogLevel
{
    Information,
    Warning,
    Error,
}

/// <summary>
/// Seams for the shared Template Catalog. The defaults keep the first-party catalog
/// URL and cache location used by the desktop application.
/// </summary>
public sealed class TemplateCatalogOptions
{
    public const string DefaultTemplatesUrl = "https://raw.githubusercontent.com/japperj/wincontainer-templates/main/templates.yaml";
    public const string DefaultMetadataUrl = "https://raw.githubusercontent.com/japperj/wincontainer-templates/main/templates.metadata.yaml";

    public string TemplatesUrl { get; init; } = DefaultTemplatesUrl;
    public string MetadataUrl { get; init; } = DefaultMetadataUrl;

    public string CacheDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WinContainers");

    public string TemplatesCacheFileName { get; init; } = "templates.yaml";
    public string MetadataCacheFileName { get; init; } = "templates.metadata.yaml";

    public TimeSpan CacheStaleness { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// When set, replaces the HTTP GET for both the catalog and its metadata.
    /// </summary>
    public Func<string, CancellationToken, Task<string>>? FetchAsync { get; init; }

    /// <summary>
    /// When false, loading from cache does not schedule a background refresh.
    /// </summary>
    public bool EnableBackgroundRefresh { get; init; } = true;

    public Action<string, TemplateCatalogLogLevel>? Log { get; init; }
}

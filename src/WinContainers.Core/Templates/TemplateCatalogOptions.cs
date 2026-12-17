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
    public const string DefaultTemplatesUrl = "https://raw.githubusercontent.com/japperj/wincontainer-templates/67107bded020aa03c71b0cd97c68dfd965b456cd/templates.yaml";
    public const string DefaultMetadataUrl = "https://raw.githubusercontent.com/japperj/wincontainer-templates/67107bded020aa03c71b0cd97c68dfd965b456cd/templates.metadata.yaml";
    public const string DefaultTemplatesSha256 = "f321273be0817d752c1a5eb502440d2e6ab08eed7963ed4541f0c97cd3be9b81";
    public const string DefaultMetadataSha256 = "7e30c122d7d0daf8b25ff588c547e73ebcb32f039ba9c9b6a313b3bef522f14a";

    public string TemplatesUrl { get; init; } = DefaultTemplatesUrl;
    public string MetadataUrl { get; init; } = DefaultMetadataUrl;
    public string? TemplatesSha256 { get; init; } = DefaultTemplatesSha256;
    public string? MetadataSha256 { get; init; } = DefaultMetadataSha256;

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
    /// Additional catalog sources merged after the first-party entries. Entries are
    /// deduplicated by template identity; first-party entries win on duplicates.
    /// </summary>
    public IReadOnlyList<TemplateCatalogSource> ExtraSources { get; init; } = [];

    /// <summary>
    /// When false, loading from cache does not schedule a background refresh.
    /// </summary>
    public bool EnableBackgroundRefresh { get; init; } = true;

    public Action<string, TemplateCatalogLogLevel>? Log { get; init; }
}

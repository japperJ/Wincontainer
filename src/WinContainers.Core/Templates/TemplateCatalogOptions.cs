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
    public const string DefaultTemplatesUrl = "https://raw.githubusercontent.com/japperj/wincontainer-templates/920c3a60610d9e7998bd37d81e3f60d7720604fd/templates.yaml";
    public const string DefaultMetadataUrl = "https://raw.githubusercontent.com/japperj/wincontainer-templates/920c3a60610d9e7998bd37d81e3f60d7720604fd/templates.metadata.yaml";
    public const string DefaultTemplatesSha256 = "55b3b17c5bcaaf187ce329868d29b5feb04ba10d80f59f31c81693f6c3d0d8ab";
    public const string DefaultMetadataSha256 = "5edd909dc8bd9787cc17c73dddf0da8aa3a61fc2812b52415c5a518616d9f6b8";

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

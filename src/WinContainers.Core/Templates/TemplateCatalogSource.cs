namespace WinContainers.Core.Templates;

public enum TemplateCatalogSourceKind
{
    Http,
    Folder,
}

/// <summary>
/// One additional Template Catalog source merged after the first-party catalog:
/// an HTTP(S) catalog document or a local folder of catalog documents.
/// </summary>
public sealed record TemplateCatalogSource(TemplateCatalogSourceKind Kind, string Location)
{
    public static TemplateCatalogSource FromUrl(string url) => new(TemplateCatalogSourceKind.Http, url);

    public static TemplateCatalogSource FromFolder(string path) => new(TemplateCatalogSourceKind.Folder, path);
}

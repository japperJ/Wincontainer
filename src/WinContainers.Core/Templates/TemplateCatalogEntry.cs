namespace WinContainers.Core.Templates;

/// <summary>
/// One entry of the Template Catalog as published by the first-party catalog document.
/// </summary>
public sealed class TemplateCatalogEntry
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public string Image { get; set; } = "";
    public string Compose { get; set; } = "";
    public string ContainerName { get; set; } = "";
    public string Website { get; set; } = "";
}

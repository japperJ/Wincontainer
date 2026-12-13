namespace WinContainers.Core.Templates;

/// <summary>
/// The resolved Template Catalog: its identity, the content-derived revision of the
/// loaded entry set, and the entries themselves.
/// </summary>
public sealed record TemplateCatalogSnapshot(
    string CatalogId,
    string Revision,
    IReadOnlyList<TemplateCatalogEntry> Entries);

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WinContainers.Core.Templates;

namespace WinContainers.Service.Templates;

public static class TemplateCatalogServiceCollectionExtensions
{
    /// <summary>
    /// Registers the shared Template Catalog: the same instance resolved by the desktop
    /// application when both hosts run the same options.
    /// </summary>
    public static IServiceCollection AddWincontainerTemplateCatalog(
        this IServiceCollection services,
        TemplateCatalogOptions? options = null)
    {
        services.TryAddSingleton(options ?? new TemplateCatalogOptions());
        services.TryAddSingleton<TemplateCatalog>();
        services.TryAddSingleton<ITemplateCatalog>(sp => sp.GetRequiredService<TemplateCatalog>());
        return services;
    }
}

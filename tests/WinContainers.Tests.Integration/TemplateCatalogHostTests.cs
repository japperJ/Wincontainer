using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using WinContainers.Core.Templates;
using WinContainers.Service.Host;

namespace WinContainers.Tests.Integration;

/// <summary>
/// The MCP service host resolves the shared Template Catalog in-process without
/// depending on the desktop application layer.
/// </summary>
public sealed class TemplateCatalogHostTests
{
    [Fact]
    public async Task ServiceHost_ResolvesTheSameSharedTemplateCatalog()
    {
        var app = ServiceHost.Build([], null, null);

        try
        {
            var catalog = app.Services.GetRequiredService<ITemplateCatalog>();

            catalog.CatalogIdentity.Should().Be(TemplateCatalog.FirstPartyCatalogId);
            app.Services.GetRequiredService<ITemplateCatalog>().Should().BeSameAs(catalog);
            app.Services.GetRequiredService<TemplateCatalog>().Should().BeSameAs(catalog);
            catalog.CurrentSnapshot.Should().BeNull();
        }
        finally
        {
            await app.DisposeAsync();
        }
    }
}

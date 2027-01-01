using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using WinContainers.Core.Templates;
using WinContainers.Runtime.Compose;
using WinContainers.Service.Host;
using WinContainers_App.Services;

namespace WinContainers.Tests.Integration;

/// <summary>
/// The MCP service host resolves the shared Template Catalog in-process without
/// depending on the desktop application layer.
/// </summary>
public sealed class TemplateCatalogHostTests
{
    [Theory]
    [InlineData("<<: *group", true)]
    [InlineData("<<: *single, web: {image: replacement}", false)]
    public void Routing_ResolvesServiceMergesWithoutInterpolation(string services, bool useStacks)
    {
        var yaml = """
            x-single: &single
              web: {image: '${IMAGE:?required at import}'}
            x-group: &group
              <<: *single
              db: {image: postgres}
            """ + "\nservices: { " + services + " }";

        TemplateCatalogService.RequiresComposeProject(yaml).Should().Be(useStacks);
    }

    private sealed class LiveCatalogFactAttribute : FactAttribute
    {
        public LiveCatalogFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("WINCONTAINERS_TEST_LIVE_CATALOG") != "1")
                Skip = "Set WINCONTAINERS_TEST_LIVE_CATALOG=1 to download the pinned catalog.";
        }
    }

    [LiveCatalogFact]
    [Trait("Category", "LiveCatalog")]
    public async Task PinnedCatalog_ContainsBothN8nDatabaseOptions_WithStackCompatiblePostgres()
    {
        var cache = Path.Combine(Path.GetTempPath(), $"wincontainer-n8n-catalog-{Guid.NewGuid():N}");
        try
        {
            var catalog = new TemplateCatalog(new TemplateCatalogOptions
            {
                CacheDirectory = cache,
                EnableBackgroundRefresh = false,
            });
            var snapshot = await catalog.GetCatalogAsync();
            var sqlite = snapshot.Entries.Should().ContainSingle(entry => entry.Name == "n8n").Which;
            var postgres = snapshot.Entries.Should()
                .ContainSingle(entry => entry.Name == "n8n with PostgreSQL").Which;

            TemplateIds.For(sqlite).Should().Be("n8n");
            TemplateIds.For(postgres).Should().Be("n8n-with-postgresql");
            postgres.Install.Should().BeNull("the multi-service template requires a Compose Project, not guided setup");
            TemplateCatalogService.RequiresComposeProject(sqlite.Compose).Should().BeFalse();
            TemplateCatalogService.RequiresComposeProject(postgres.Compose).Should().BeTrue();

            var sqliteConfig = ComposeFileParser.Parse(sqlite.Compose);
            sqliteConfig.Services.Should().ContainSingle();
            sqliteConfig.Services["n8n"].Environment.GetValueOrDefault("DB_TYPE", "sqlite").Should().Be("sqlite");

            var postgresConfig = ComposeFileParser.Parse(postgres.Compose);
            postgresConfig.Services.Keys.Should().BeEquivalentTo("n8n", "postgres");
            postgresConfig.Services.Values.Should().OnlyContain(service =>
                service.Restart == null || service.Restart == "no" || service.Restart == "always");
            postgresConfig.Services["n8n"].DependsOn.Should().Contain("postgres", "service_healthy");
            postgresConfig.Services["n8n"].Environment.Should().Contain("DB_TYPE", "postgresdb");
            postgresConfig.Services["n8n"].Environment.Should().Contain("DB_POSTGRESDB_HOST", "postgres");
            postgresConfig.Services["postgres"].Healthcheck.Should().NotBeNull();
            postgresConfig.Services["postgres"].Ports.Should().BeEmpty();
            postgresConfig.Volumes.Keys.Should().BeEquivalentTo("n8n_postgres_data", "n8n_postgres_config");

            var metadata = await catalog.GetMetadataAsync();
            metadata.Should().ContainKey(postgres.Name);
            metadata[postgres.Name].Image.Should().Be(postgres.Image);
            if (Environment.GetEnvironmentVariable("WINCONTAINERS_TEST_WSLC_REVIEW") == "1")
            {
                var driver = new WinContainers.Runtime.WslcDriver();
                var store = new ComposeProjectStore(cache, new WinContainers.Runtime.DpapiContainerConfigProtector());
                var service = new ComposeProjectService(store, new ComposeReviewStore(TimeProvider.System),
                    driver, TimeProvider.System, new WinContainers.Runtime.ImageBuildService(driver));
                var result = await service.ReviewImportAsync(
                    new WinContainers.Core.Compose.ComposeImportRequest(postgres.Compose, TemplateIds.For(postgres)), []);
                service.DiscardReview(result.Review.ReviewToken);
                result.Review.Rows.Where(row => row.Outcome == WinContainers.Core.Compose.ComposeReviewOutcome.Blocked)
                    .Select(row => row.Setting + ": " + row.Message).Should().BeEmpty();
                result.Review.HasBlockers.Should().BeFalse();
                result.Review.Plan!.CanApply.Should().BeTrue();
                store.Get(result.Project.ProjectName).Should().BeNull();
            }
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, recursive: true);
        }
    }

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

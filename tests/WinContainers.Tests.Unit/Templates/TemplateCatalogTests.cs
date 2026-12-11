using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using WinContainers.Core.Templates;
using WinContainers.Service.Templates;

namespace WinContainers.Tests.Unit.Templates;

/// <summary>
/// Verifies that the shared Template Catalog resolves the same identity, revision
/// and entry set for the desktop configuration and the service host configuration.
/// </summary>
public sealed class TemplateCatalogTests : IDisposable
{
    private const string TwoEntryCatalogYaml = """
        - name: Alpine
          description: Minimal Linux
          category: Base
          image: alpine:3.20
          compose: "services:\n  alpine:\n    image: alpine:3.20"
          container_name: alpine
          website: https://alpinelinux.org
        - name: Valkey
          description: In-memory data store
          category: Databases
          image: valkey/valkey:8
          compose: "services:\n  valkey:\n    image: valkey/valkey:8\n    ports:\n      - \"6379:6379\""
          container_name: valkey
          website: https://valkey.io
        """;

    private const string MetadataJson = """
        [
          {
            "name": "Alpine",
            "image": "alpine:3.20",
            "verification": { "status": "unknown", "source": "catalog" }
          },
          {
            "name": "Valkey",
            "image": "valkey/valkey:8",
            "access": { "urls": ["http://localhost:6379"], "ports": [ { "service": "valkey", "host": 6379, "container": 6379 } ] },
            "verification": { "status": "unknown", "source": "catalog" }
          }
        ]
        """;

    private readonly string _rootDirectory = Path.Combine(
        AppContext.BaseDirectory,
        "template-catalog-tests",
        Guid.NewGuid().ToString("N"));

    public TemplateCatalogTests()
    {
        Directory.CreateDirectory(_rootDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDirectory))
            Directory.Delete(_rootDirectory, recursive: true);
    }

    [Fact]
    public async Task DesktopAndServiceCatalog_ReportSameIdentityRevisionAndEntries_AfterSameRefresh()
    {
        var desktop = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            FetchAsync = (_, _) => Task.FromResult(TwoEntryCatalogYaml),
        });

        var desktopSnapshot = await desktop.GetCatalogAsync();

        var services = new ServiceCollection();
        services.AddWincontainerTemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            FetchAsync = (_, _) => throw new HttpRequestException("offline"),
        });

        using var provider = services.BuildServiceProvider();
        var serviceCatalog = provider.GetRequiredService<ITemplateCatalog>();
        var serviceSnapshot = await serviceCatalog.GetCatalogAsync();

        serviceCatalog.CatalogIdentity.Should().Be(desktop.CatalogIdentity);
        serviceSnapshot.CatalogId.Should().Be(desktopSnapshot.CatalogId);
        serviceSnapshot.Revision.Should().Be(desktopSnapshot.Revision);
        serviceSnapshot.Entries.Select(Describe).Should().Equal(desktopSnapshot.Entries.Select(Describe));
        serviceSnapshot.Entries.Select(entry => entry.Name).Should().Equal("Alpine", "Valkey");
    }

    [Fact]
    public async Task BundledSeeds_AreServed_WhenRemoteAndCacheAreUnavailable()
    {
        var offline = new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            FetchAsync = (_, _) => throw new HttpRequestException("offline"),
        };

        var snapshot = await new TemplateCatalog(offline).GetCatalogAsync();
        var serviceSnapshot = await new TemplateCatalog(offline).GetCatalogAsync();

        snapshot.Entries.Select(entry => entry.Name)
            .Should().Equal("Nginx", "Redis", "Postgres", "Portainer", "Home Assistant", "n8n");
        snapshot.Entries.Select(entry => entry.Category).Distinct()
            .Should().Equal("Web", "Databases", "Management", "Home", "Automation");
        snapshot.Entries[0].Compose.Should().Be(
            "services:\n  web:\n    image: nginx:latest\n    ports:\n      - \"8080:80\"");
        snapshot.Revision.Should().Be(serviceSnapshot.Revision);
    }

    [Fact]
    public async Task RefreshFailure_KeepsTheCurrentCatalogAndRevision()
    {
        var requestCount = 0;
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            FetchAsync = (_, _) => ++requestCount == 1
                ? Task.FromResult(TwoEntryCatalogYaml)
                : throw new HttpRequestException("offline"),
        });

        var initial = await catalog.GetCatalogAsync();
        var afterFailedRefresh = await catalog.RefreshAsync();

        afterFailedRefresh.Entries.Select(entry => entry.Name).Should().Equal("Alpine", "Valkey");
        afterFailedRefresh.Revision.Should().Be(initial.Revision);
        catalog.CurrentSnapshot!.Revision.Should().Be(initial.Revision);
    }

    [Fact]
    public async Task StaleCache_IsIgnored_AndSeedsAreServed()
    {
        var templatePath = WriteCacheFromTwoEntryCatalog();
        File.SetLastWriteTimeUtc(templatePath, DateTime.UtcNow.AddHours(-25));

        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            FetchAsync = (_, _) => throw new HttpRequestException("offline"),
        });

        var snapshot = await catalog.GetCatalogAsync();

        snapshot.Entries.Select(entry => entry.Name)
            .Should().Equal("Nginx", "Redis", "Postgres", "Portainer", "Home Assistant", "n8n");
    }

    [Fact]
    public async Task MetadataCache_IsServedToTheSecondHost()
    {
        var first = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            FetchAsync = (url, _) => Task.FromResult(url.EndsWith(".metadata.yaml", StringComparison.Ordinal)
                ? MetadataJson
                : TwoEntryCatalogYaml),
        });
        await first.GetMetadataAsync();

        var second = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            FetchAsync = (_, _) => throw new HttpRequestException("offline"),
        });
        var metadata = await second.GetMetadataAsync();

        metadata.Keys.Should().Equal("Alpine", "Valkey");
        metadata["Valkey"].Access.Ports.Single().Host.Should().Be(6379);
        metadata["Valkey"].Verification.Source.Should().Be("catalog");
    }

    private string WriteCacheFromTwoEntryCatalog()
    {
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            FetchAsync = (_, _) => Task.FromResult(TwoEntryCatalogYaml),
        });
        catalog.GetCatalogAsync().GetAwaiter().GetResult();
        return Path.Combine(_rootDirectory, "templates.yaml");
    }

    private static string Describe(TemplateCatalogEntry entry) =>
        $"{entry.Name}|{entry.Description}|{entry.Category}|{entry.Image}|{entry.Compose}|{entry.ContainerName}|{entry.Website}";
}

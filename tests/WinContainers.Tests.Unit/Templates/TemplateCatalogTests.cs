using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;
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
            TemplatesSha256 = null,
            MetadataSha256 = null,
            FetchAsync = (_, _) => Task.FromResult(TwoEntryCatalogYaml),
        });

        var desktopSnapshot = await desktop.GetCatalogAsync();

        var services = new ServiceCollection();
        services.AddWincontainerTemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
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
            "services:\n  web:\n    image: nginx:latest\n    ports:\n      - \"18080:80\"");
        snapshot.Revision.Should().Be(serviceSnapshot.Revision);
    }

    private const string RemoteCatalogWithoutInstallDefinitions = """
        - name: PostgreSQL
          description: Advanced open-source relational database
          category: Databases
          image: postgres:16
          container_name: postgres
          website: https://postgresql.org
          compose: |
            services:
              db:
                image: postgres:16
        - name: Alpine
          description: Minimal Linux distribution
          category: Base
          image: alpine:3.20
          container_name: alpine
          website: https://alpinelinux.org
        """;

    [Fact]
    public async Task EntryPublishedWithoutAnInstallDefinition_InheritsTheBundledDefinition()
    {
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            FetchAsync = (_, _) => Task.FromResult(RemoteCatalogWithoutInstallDefinitions),
        });

        var snapshot = await catalog.GetCatalogAsync();

        var postgres = snapshot.Entries.Single(entry => entry.Install is not null);
        postgres.Name.Should().Be("Postgres");
        postgres.Install!.TemplateId.Should().Be("postgres");
        postgres.Install.Image.Should().Be(
            "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a");

        // The catalog document still supplies the presentation it owns.
        postgres.Description.Should().Be("Advanced open-source relational database");
        postgres.Image.Should().Be("postgres:16");

        var evaluation = TemplateInstallValidator.Evaluate(snapshot, postgres);
        evaluation.IsInstallable.Should().BeTrue(evaluation.Reason);

        snapshot.Entries.Single(entry => entry.Name == "Alpine").Install.Should().BeNull();
    }

    private const string RemoteCatalogWithPublishedInstallDefinition = """
        - name: PostgreSQL
          description: Advanced open-source relational database
          category: Databases
          image: postgres:16
          container_name: postgres
          website: https://postgresql.org
          install:
            schema_version: 1
            template_id: postgres
            image: postgres:16-published
            services:
              - name: published-db
                container_name: postgres
                ports:
                  - container: 5432
                    protocol: tcp
                volumes:
                  - name: published-postgres-data
                    container_path: /var/lib/postgresql/data
            parameters:
              - name: port
                label: Published host port
                type: port
                target: host_port
                required: false
                default: "15432"
              - name: volume
                label: Published volume name
                type: volume_name
                target: volume_name
                required: false
                default: published-postgres-data
            secrets:
              - name: POSTGRES_PASSWORD
                label: Published PostgreSQL password
            readiness:
              kind: tcp
              port: 5432
        - name: Alpine
          description: Minimal Linux distribution
          category: Base
          image: alpine:3.20
          container_name: alpine
          website: https://alpinelinux.org
        """;

    [Fact]
    public async Task EntryPublishedWithAnInstallDefinition_KeepsItsOwnDefinitionOverTheBundledSeed()
    {
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            FetchAsync = (_, _) => Task.FromResult(RemoteCatalogWithPublishedInstallDefinition),
        });

        var snapshot = await catalog.GetCatalogAsync();

        // The merge only fills in entries that publish no definition: a published definition
        // always wins, and the entry keeps the name the catalog document gave it.
        snapshot.Entries.Select(entry => entry.Name).Should().Equal("PostgreSQL", "Alpine");
        snapshot.Entries.Should().NotContain(entry => entry.Name == "Postgres");

        var postgres = snapshot.Entries[0];
        postgres.Name.Should().Be("PostgreSQL");
        postgres.Install.Should().NotBeNull();
        postgres.Install!.TemplateId.Should().Be("postgres");
        postgres.Install.Image.Should().Be("postgres:16-published");
        postgres.Install.Services.Should().ContainSingle();
        postgres.Install.Services[0].Name.Should().Be("published-db");
        postgres.Install.Services[0].Volumes.Should().ContainSingle();
        postgres.Install.Services[0].Volumes[0].Name.Should().Be("published-postgres-data");
        postgres.Install.Parameters.Should().Contain(parameter =>
            parameter.Name == "port" && parameter.DefaultValue == "15432");
        postgres.Install.Secrets.Should().ContainSingle();
        postgres.Install.Secrets[0].Label.Should().Be("Published PostgreSQL password");

        // The bundled Postgres seed would have supplied a pinned digest and its own volume name.
        postgres.Install.Image.Should().NotBe(
            "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a");
        postgres.Install.Services[0].Volumes.Should().NotContain(volume => volume.Name == "postgres-data");
    }

    [Fact]
    public async Task RefreshFailure_KeepsTheCurrentCatalogAndRevision()
    {
        var requestCount = 0;
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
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
            TemplatesSha256 = null,
            MetadataSha256 = null,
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
            TemplatesSha256 = null,
            MetadataSha256 = null,
            FetchAsync = (url, _) => Task.FromResult(url.EndsWith(".metadata.yaml", StringComparison.Ordinal)
                ? MetadataJson
                : TwoEntryCatalogYaml),
        });
        await first.GetMetadataAsync();

        var second = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            FetchAsync = (_, _) => throw new HttpRequestException("offline"),
        });
        var metadata = await second.GetMetadataAsync();

        metadata.Keys.Should().Equal("Alpine", "Valkey");
        metadata["Valkey"].Access.Ports.Single().Host.Should().Be(6379);
        metadata["Valkey"].Verification.Source.Should().Be("catalog");
    }

    [Fact]
    public void Defaults_ArePinnedToAnImmutableCommitAndExpectedDigests()
    {
        TemplateCatalogOptions.DefaultTemplatesUrl.Should().Contain("67107bded020aa03c71b0cd97c68dfd965b456cd");
        TemplateCatalogOptions.DefaultMetadataUrl.Should().Contain("67107bded020aa03c71b0cd97c68dfd965b456cd");
        TemplateCatalogOptions.DefaultTemplatesUrl.Should().NotContain("/main/");
        TemplateCatalogOptions.DefaultMetadataUrl.Should().NotContain("/main/");
        TemplateCatalogOptions.DefaultTemplatesSha256.Should().NotBeNullOrWhiteSpace();
        TemplateCatalogOptions.DefaultMetadataSha256.Should().NotBeNullOrWhiteSpace();

        var options = new TemplateCatalogOptions();
        options.TemplatesSha256.Should().Be(TemplateCatalogOptions.DefaultTemplatesSha256);
        options.MetadataSha256.Should().Be(TemplateCatalogOptions.DefaultMetadataSha256);
    }

    [Fact]
    public async Task MatchingExpectedHash_AllowsRemoteCatalogAndPreservesRawCacheText()
    {
        var expectedHash = Sha256(TwoEntryCatalogYaml);
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = expectedHash,
            MetadataSha256 = null,
            FetchAsync = (_, _) => Task.FromResult(TwoEntryCatalogYaml),
        });

        var snapshot = await catalog.GetCatalogAsync();

        snapshot.Entries.Select(entry => entry.Name).Should().Equal("Alpine", "Valkey");
        File.ReadAllText(Path.Combine(_rootDirectory, "templates.yaml"))
            .Should().Be(TwoEntryCatalogYaml);
    }

    [Fact]
    public async Task MismatchedRemoteHash_FailsClosedToBundledSeeds()
    {
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = Sha256("different content"),
            MetadataSha256 = null,
            FetchAsync = (_, _) => Task.FromResult(TwoEntryCatalogYaml),
        });

        var snapshot = await catalog.GetCatalogAsync();

        snapshot.Entries.Select(entry => entry.Name)
            .Should().Equal("Nginx", "Redis", "Postgres", "Portainer", "Home Assistant", "n8n");
        File.Exists(Path.Combine(_rootDirectory, "templates.yaml")).Should().BeFalse();
    }

    [Fact]
    public async Task MismatchedCacheHash_IsRejectedAndSeedsAreServed()
    {
        var expectedHash = Sha256(TwoEntryCatalogYaml);
        var first = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = expectedHash,
            MetadataSha256 = null,
            FetchAsync = (_, _) => Task.FromResult(TwoEntryCatalogYaml),
        });
        await first.GetCatalogAsync();
        await File.AppendAllTextAsync(Path.Combine(_rootDirectory, "templates.yaml"), "\n# tampered");

        var second = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = expectedHash,
            MetadataSha256 = null,
            FetchAsync = (_, _) => throw new HttpRequestException("offline"),
        });

        var snapshot = await second.GetCatalogAsync();

        snapshot.Entries.Select(entry => entry.Name)
            .Should().Equal("Nginx", "Redis", "Postgres", "Portainer", "Home Assistant", "n8n");
    }

    private const string ExtraCatalogYaml = """
        - name: Alpine
          description: Duplicate from an extra source
          category: Base
          image: alpine:extra
          container_name: alpine
        - name: Caddy
          description: Web server
          category: Web
          image: caddy:2
          container_name: caddy
          website: https://caddyserver.com
        """;

    [Fact]
    public async Task HttpExtraSource_IsMerged_AndFirstPartyEntriesWinOnDuplicates()
    {
        const string extraUrl = "https://extra.example/templates.yaml";
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            ExtraSources = [TemplateCatalogSource.FromUrl(extraUrl)],
            FetchAsync = (url, _) => url == extraUrl
                ? Task.FromResult(ExtraCatalogYaml)
                : Task.FromResult(TwoEntryCatalogYaml),
        });

        var snapshot = await catalog.GetCatalogAsync();

        snapshot.Entries.Select(entry => entry.Name).Should().Equal("Alpine", "Valkey", "Caddy");
        snapshot.Entries[0].Description.Should().Be("Minimal Linux");
        snapshot.Entries[0].Image.Should().Be("alpine:3.20");
    }

    [Fact]
    public async Task UnreachableHttpExtraSource_IsIgnored_AndTheCatalogStillLoads()
    {
        const string offlineUrl = "https://down.example/templates.yaml";
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            ExtraSources = [TemplateCatalogSource.FromUrl(offlineUrl)],
            FetchAsync = (url, _) => url == offlineUrl
                ? throw new HttpRequestException("offline")
                : Task.FromResult(TwoEntryCatalogYaml),
        });

        var snapshot = await catalog.GetCatalogAsync();

        snapshot.Entries.Select(entry => entry.Name).Should().Equal("Alpine", "Valkey");
    }

    [Fact]
    public async Task FolderExtraSource_ReadsYamlAndJsonFiles_AndAMissingFolderIsIgnored()
    {
        var folder = Path.Combine(_rootDirectory, "extra-templates");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "caddy.yaml"), """
            - name: Caddy
              description: Web server
              category: Web
              image: caddy:2
              container_name: caddy
            """);
        await File.WriteAllTextAsync(Path.Combine(folder, "dns.json"), """
            [
              { "name": "AdGuard", "description": "DNS", "category": "Network", "image": "adguard/adguardhome", "containerName": "adguard" }
            ]
            """);
        await File.WriteAllTextAsync(Path.Combine(folder, "zextra.json"), """
            [
              { "name": "MinIO", "description": "Object storage", "category": "Storage", "image": "minio/minio", "container_name": "minio" }
            ]
            """);
        await File.WriteAllTextAsync(Path.Combine(folder, "notes.txt"), "not a catalog");

        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            ExtraSources =
            [
                TemplateCatalogSource.FromFolder(folder),
                TemplateCatalogSource.FromFolder(Path.Combine(_rootDirectory, "missing-folder")),
            ],
            FetchAsync = (_, _) => Task.FromResult(TwoEntryCatalogYaml),
        });

        var snapshot = await catalog.GetCatalogAsync();

        snapshot.Entries.Select(entry => entry.Name).Should().Equal("Alpine", "Valkey", "Caddy", "AdGuard", "MinIO");
        snapshot.Entries.Single(entry => entry.Name == "AdGuard").ContainerName.Should().Be("adguard");
        snapshot.Entries.Single(entry => entry.Name == "MinIO").ContainerName.Should().Be("minio");
    }

    [Fact]
    public async Task JsonExtraSource_SkipsNullEntries()
    {
        const string extraUrl = "https://extra.example/templates.json";
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            ExtraSources = [TemplateCatalogSource.FromUrl(extraUrl)],
            FetchAsync = (url, _) => url == extraUrl
                ? Task.FromResult("""[{"name":"Caddy","image":"caddy:2"},null]""")
                : Task.FromResult(TwoEntryCatalogYaml),
        });

        var snapshot = await catalog.GetCatalogAsync();

        snapshot.Entries.Select(entry => entry.Name).Should().Equal("Alpine", "Valkey", "Caddy");
    }

    [Fact]
    public async Task CamelCaseJsonExtraSource_PreservesAliasedEntryAndInstallFields()
    {
        const string extraUrl = "https://extra.example/grafana.json";
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            ExtraSources = [TemplateCatalogSource.FromUrl(extraUrl)],
            FetchAsync = (url, _) => url == extraUrl
                ? Task.FromResult("""
                    [
                      {
                        "name": "Grafana",
                        "image": "grafana/grafana",
                        "containerName": "grafana",
                        "install": {
                          "schemaVersion": 1,
                          "templateId": "grafana",
                          "image": "grafana/grafana",
                          "services": [
                            {
                              "name": "grafana",
                              "containerName": "grafana",
                              "ports": [ { "container": 3000, "protocol": "tcp" } ]
                            }
                          ]
                        }
                      }
                    ]
                    """)
                : Task.FromResult(TwoEntryCatalogYaml),
        });

        var snapshot = await catalog.GetCatalogAsync();

        var grafana = snapshot.Entries.Single(entry => entry.Name == "Grafana");
        grafana.ContainerName.Should().Be("grafana");
        grafana.Install.Should().NotBeNull();
        grafana.Install!.SchemaVersion.Should().Be(1);
        grafana.Install.TemplateId.Should().Be("grafana");
        grafana.Install.Services.Should().ContainSingle();
        grafana.Install.Services[0].ContainerName.Should().Be("grafana");
        grafana.Install.Services[0].Ports.Should().ContainSingle().Which.Container.Should().Be(3000);
    }

    [Fact]
    public async Task Refresh_WhileRemoteIsOffline_StillPublishesReloadedExtraSources()
    {
        var folder = Path.Combine(_rootDirectory, "offline-refresh-templates");
        Directory.CreateDirectory(folder);

        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            ExtraSources = [TemplateCatalogSource.FromFolder(folder)],
            FetchAsync = (_, _) => throw new HttpRequestException("offline"),
        });

        (await catalog.GetCatalogAsync()).Entries.Should().NotContain(entry => entry.Name == "Caddy");

        var caddyPath = Path.Combine(folder, "caddy.yaml");
        await File.WriteAllTextAsync(caddyPath, """
            - name: Caddy
              description: Web server
              category: Web
              image: caddy:2
            """);

        var refreshed = await catalog.RefreshAsync();

        refreshed.Entries.Should().Contain(entry => entry.Name == "Caddy");
        (await catalog.GetCatalogAsync()).Entries.Should().Contain(entry => entry.Name == "Caddy");

        File.Delete(caddyPath);
        var afterRemoval = await catalog.RefreshAsync();

        afterRemoval.Entries.Should().NotContain(entry => entry.Name == "Caddy");
    }

    [Fact]
    public async Task DuplicateAcrossExtraSources_KeepsTheFirstExtraEntry()
    {
        const string firstUrl = "https://first.example/templates.yaml";
        const string secondUrl = "https://second.example/templates.yaml";
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            ExtraSources = [TemplateCatalogSource.FromUrl(firstUrl), TemplateCatalogSource.FromUrl(secondUrl)],
            FetchAsync = (url, _) => url switch
            {
                firstUrl => Task.FromResult("""
                    - name: Caddy
                      description: First
                      category: Web
                      image: caddy:first
                    """),
                secondUrl => Task.FromResult("""
                    - name: Caddy
                      description: Second
                      category: Web
                      image: caddy:second
                    """),
                _ => Task.FromResult(TwoEntryCatalogYaml),
            },
        });

        var snapshot = await catalog.GetCatalogAsync();

        var caddy = snapshot.Entries.Should().ContainSingle(entry => entry.Name == "Caddy").Subject;
        caddy.Image.Should().Be("caddy:first");
    }

    [Fact]
    public async Task Refresh_ReloadsExtraSources()
    {
        var folder = Path.Combine(_rootDirectory, "refreshable-templates");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "caddy.yaml"), """
            - name: Caddy
              description: Web server
              category: Web
              image: caddy:2
            """);

        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            ExtraSources = [TemplateCatalogSource.FromFolder(folder)],
            FetchAsync = (_, _) => Task.FromResult(TwoEntryCatalogYaml),
        });

        (await catalog.GetCatalogAsync()).Entries.Should().Contain(entry => entry.Name == "Caddy");

        await File.WriteAllTextAsync(Path.Combine(folder, "dns.yaml"), """
            - name: AdGuard
              description: DNS
              category: Network
              image: adguard/adguardhome
            """);

        var refreshed = await catalog.RefreshAsync();

        refreshed.Entries.Should().Contain(entry => entry.Name == "AdGuard");
        refreshed.Entries.Should().Contain(entry => entry.Name == "Caddy");
    }

    private string WriteCacheFromTwoEntryCatalog()
    {
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _rootDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            FetchAsync = (_, _) => Task.FromResult(TwoEntryCatalogYaml),
        });
        catalog.GetCatalogAsync().GetAwaiter().GetResult();
        return Path.Combine(_rootDirectory, "templates.yaml");
    }

    private static string Describe(TemplateCatalogEntry entry) =>
        $"{entry.Name}|{entry.Description}|{entry.Category}|{entry.Image}|{entry.Compose}|{entry.ContainerName}|{entry.Website}";

    private static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

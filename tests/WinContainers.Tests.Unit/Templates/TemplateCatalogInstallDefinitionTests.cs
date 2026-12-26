using System.Text.Json;
using FluentAssertions;
using WinContainers.Core.Templates;
using WinContainers.Service.Mcp;
using WinContainers.Service.Templates;

namespace WinContainers.Tests.Unit.Templates;

/// <summary>
/// Verifies the bundled validated Install definitions and how they attach to matching entries
/// from the pinned first-party catalog. A merged entry keeps the catalog presentation, but the
/// validated plan, preview and MCP metadata must use the digest-pinned bundled image.
/// </summary>
public sealed class TemplateCatalogInstallDefinitionTests : IDisposable
{
    private const string NginxPinnedImage =
        "nginx:latest@sha256:d7651a0bea498cc758e97b83fd83bfd43971169f4a5ef8009ccda1cec48813e7";

    private const string RedisPinnedImage =
        "redis:latest@sha256:1a83f8503a70bf0197c8a1dbf96a12ade5954714e9170955cc6e9159431b7a71";

    private const string PostgresPinnedImage =
        "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    private const string HomeAssistantPinnedImage =
        "ghcr.io/home-assistant/home-assistant:stable@sha256:fa89e5dd48140095bf5294949a4c8fdf5fd1bcf25bd2ef5b94638a68a140bbae";

    private const string N8nPinnedImage =
        "n8nio/n8n:latest@sha256:159f0a34add1ebc16dfc788997f2c2d7efafc505527ce735564245520df7d7b4";

    private const string PinnedCatalogEntriesWithoutInstallDefinitions = """
        - name: Nginx
          description: High-performance static web server and reverse proxy
          category: Web & CMS
          image: nginx:latest
          container_name: nginx-web
          website: https://nginx.org
          compose: |
            services:
              web:
                image: nginx:latest
                ports:
                  - "18080:80"
        - name: Redis
          description: In-memory data structure store, cache, and message broker
          category: Databases & Messaging
          image: redis:latest
          container_name: redis
          website: https://redis.io
          compose: |
            services:
              cache:
                image: redis:latest
                ports:
                  - "6379:6379"
        - name: PostgreSQL
          description: Advanced open-source relational database
          category: Databases & Messaging
          image: postgres:16
          container_name: postgres
          website: https://postgresql.org
          compose: |
            services:
              db:
                image: postgres:16
                environment:
                  POSTGRES_PASSWORD: postgres
                ports:
                  - "5432:5432"
        - name: Portainer
          description: Lightweight container management UI
          category: Monitoring & Management
          image: portainer/portainer-ce:latest
          container_name: portainer
          website: https://portainer.io
          compose: |
            services:
              portainer:
                image: portainer/portainer-ce:latest
                ports:
                  - "9000:9000"
                volumes:
                  - /var/run/docker.sock:/var/run/docker.sock
        - name: Home Assistant
          description: Open-source home automation platform
          category: Home & IoT
          image: ghcr.io/home-assistant/home-assistant:stable
          container_name: homeassistant
          website: https://home-assistant.io
          compose: |
            services:
              homeassistant:
                image: ghcr.io/home-assistant/home-assistant:stable
                ports:
                  - "8123:8123"
                volumes:
                  - ./config:/config
        - name: n8n
          description: Workflow automation with visual editor
          category: AI & Automation
          image: n8nio/n8n:latest
          container_name: n8n
          website: https://n8n.io
          compose: |
            services:
              n8n:
                image: n8nio/n8n:latest
                ports:
                  - "5678:5678"
                environment:
                  N8N_HOST: localhost
                  N8N_PORT: 5678
                volumes:
                  - n8n_data:/home/node/.n8n
        """;

    private readonly string _cacheDirectory = Path.Combine(
        AppContext.BaseDirectory,
        "template-catalog-install-tests",
        Guid.NewGuid().ToString("N"));

    public TemplateCatalogInstallDefinitionTests()
    {
        Directory.CreateDirectory(_cacheDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_cacheDirectory))
            Directory.Delete(_cacheDirectory, recursive: true);
    }

    [Fact]
    public void BundledSeeds_ExposeValidatedInstallDefinitionsWithPinnedImages()
    {
        var snapshot = new TemplateCatalogSnapshot(
            TemplateCatalog.FirstPartyCatalogId,
            "revision-test",
            TemplateCatalogSeed.Entries);

        var evaluations = TemplateInstallValidator.EvaluateAll(snapshot);
        var installable = evaluations.Where(evaluation => evaluation.IsInstallable).ToArray();

        installable.Should().HaveCount(5);
        snapshot.Entries
            .Where(entry => entry.Install is { IsEmpty: false })
            .Select(entry => entry.Name)
            .Should().BeEquivalentTo(["Nginx", "Redis", "Postgres", "Home Assistant", "n8n"]);

        snapshot.Entries.Single(entry => entry.Name == "Portainer").Install.Should().BeNull();
        var portainer = TemplateInstallValidator.Evaluate(
            snapshot,
            snapshot.Entries.Single(entry => entry.Name == "Portainer"));
        portainer.IsInstallable.Should().BeFalse();
        portainer.Field.Should().Be("install");

        foreach (var entry in snapshot.Entries.Where(entry => entry.Install is { IsEmpty: false }))
        {
            entry.Install!.SchemaVersion.Should().Be(TemplateInstallValidator.CurrentSchemaVersion);
            entry.Install.TemplateId.Should().Be(TemplateIds.FromName(entry.Name));
            entry.Install.Image.Should().Be(entry.Image);
            entry.Install.Image.Should().MatchRegex("@sha256:[a-f0-9]{64}$");
            entry.Install.Services.Should().ContainSingle();
            entry.Install.Parameters.Should().NotBeEmpty();

            var evaluation = TemplateInstallValidator.Evaluate(snapshot, entry);
            evaluation.IsInstallable.Should().BeTrue(evaluation.Reason);
            evaluation.Plan!.Service.ContainerName.Should().NotBeNullOrWhiteSpace();
            evaluation.Plan.Readiness.Kind.Should().BeOneOf("stable-running", "tcp", "http");
        }
    }

    [Fact]
    public async Task CatalogEntriesMatchingBundledSeeds_InheritValidatedInstallDefinitions()
    {
        var catalog = await LoadCatalogAsync();
        var snapshot = await catalog.GetCatalogAsync();

        var installable = snapshot.Entries
            .Where(entry => TemplateInstallValidator.Evaluate(snapshot, entry).IsInstallable)
            .ToArray();

        installable.Select(entry => entry.Name)
            .Should().BeEquivalentTo(["Nginx", "Redis", "Postgres", "Home Assistant", "n8n"]);

        var portainer = snapshot.Entries.Single(entry => entry.ContainerName == "portainer");
        var portainerEvaluation = TemplateInstallValidator.Evaluate(snapshot, portainer);
        portainerEvaluation.Status.Should().Be(TemplateInstallValidator.NotInstallableStatus);
        portainerEvaluation.Field.Should().Be("install");

        var nginx = snapshot.Entries.Single(entry => entry.Name == "Nginx");
        nginx.Description.Should().Be("High-performance static web server and reverse proxy");
        nginx.Image.Should().Be("nginx:latest");
        nginx.Compose.Should().Contain("services:");
        nginx.Install!.Image.Should().Be(NginxPinnedImage);

        var nginxPlan = TemplateInstallValidator.Evaluate(snapshot, nginx).Plan!;
        nginxPlan.TemplateId.Should().Be("nginx");
        nginxPlan.Image.Should().Be(NginxPinnedImage);
        nginxPlan.Service.ContainerName.Should().Be("nginx-web");
        nginxPlan.Service.Ports.Should().ContainSingle()
            .Which.Should().Be(new TemplateInstallPortPlan(80, "tcp"));
        nginxPlan.Parameters.Select(parameter => (parameter.Name, parameter.Type))
            .Should().Equal(("container_name", "string"), ("port", "port"));
        nginxPlan.Secrets.Should().BeEmpty();
        nginxPlan.Readiness.Should().Be(new TemplateInstallReadinessPlan("http", 80, "/", 200));

        var redisPlan = TemplateInstallValidator.Evaluate(
            snapshot,
            snapshot.Entries.Single(entry => entry.Name == "Redis")).Plan!;
        redisPlan.Image.Should().Be(RedisPinnedImage);
        redisPlan.Service.Volumes.Should().ContainSingle()
            .Which.Should().Be(new TemplateInstallVolumePlan("redis-data", "/data"));
        redisPlan.Readiness.Should().Be(new TemplateInstallReadinessPlan("tcp", 6379, null, null));

        var postgres = snapshot.Entries.Single(entry => entry.Name == "Postgres");
        postgres.Install!.Image.Should().Be(PostgresPinnedImage);
        var postgresEvaluation = TemplateInstallValidator.Evaluate(snapshot, postgres);
        postgresEvaluation.IsInstallable.Should().BeTrue(postgresEvaluation.Reason);
        var postgresPlan = postgresEvaluation.Plan!;
        postgresPlan.TemplateId.Should().Be("postgres");
        postgresPlan.Image.Should().Be(PostgresPinnedImage);
        postgresPlan.Secrets.Should().ContainSingle().Which.Name.Should().Be("POSTGRES_PASSWORD");
        postgresPlan.Readiness.Should().Be(new TemplateInstallReadinessPlan("tcp", 5432, null, null));

        var homeAssistantPlan = TemplateInstallValidator.Evaluate(
            snapshot,
            snapshot.Entries.Single(entry => entry.Name == "Home Assistant")).Plan!;
        homeAssistantPlan.TemplateId.Should().Be("home-assistant");
        homeAssistantPlan.Image.Should().Be(HomeAssistantPinnedImage);
        homeAssistantPlan.Service.ContainerName.Should().Be("homeassistant");
        homeAssistantPlan.Service.Volumes.Should().ContainSingle()
            .Which.Should().Be(new TemplateInstallVolumePlan("homeassistant-config", "/config"));
        homeAssistantPlan.Readiness.Should().Be(new TemplateInstallReadinessPlan("http", 8123, "/", 200));

        var n8nPlan = TemplateInstallValidator.Evaluate(
            snapshot,
            snapshot.Entries.Single(entry => entry.Name == "n8n")).Plan!;
        n8nPlan.Image.Should().Be(N8nPinnedImage);
        n8nPlan.Service.Volumes.Should().ContainSingle()
            .Which.Should().Be(new TemplateInstallVolumePlan("n8n-data", "/home/node/.n8n"));
        n8nPlan.Readiness.Should().Be(new TemplateInstallReadinessPlan("http", 5678, "/healthz", 200));
    }

    [Fact]
    public async Task McpTemplateDiscovery_ReportsInstallabilityAndInstallMetadataForMergedCatalog()
    {
        var catalog = await LoadCatalogAsync();

        var search = await WinContainers.Service.Mcp.WincontainerTools.SearchTemplates(
            catalog, CancellationToken.None);

        using var searchEnvelope = JsonDocument.Parse(search);
        searchEnvelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
        using var searchResult = JsonDocument.Parse(
            searchEnvelope.RootElement.GetProperty("result").GetString()!);
        var summaries = searchResult.RootElement.GetProperty("templates").EnumerateArray().ToArray();

        summaries.Should().HaveCount(6);
        var installableIds = summaries
            .Where(template => template.GetProperty("installability").GetProperty("status").GetString() == "installable")
            .Select(template => template.GetProperty("id").GetString())
            .ToArray();
        installableIds.Should().BeEquivalentTo(["nginx", "redis", "postgres", "home-assistant", "n8n"]);
        summaries.Single(template => template.GetProperty("id").GetString() == "portainer")
            .GetProperty("installability").GetProperty("status").GetString()
            .Should().Be("not_installable");

        var nginxDetail = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            catalog, "nginx", CancellationToken.None);
        using var nginxEnvelope = JsonDocument.Parse(nginxDetail);
        using var nginxResult = JsonDocument.Parse(
            nginxEnvelope.RootElement.GetProperty("result").GetString()!);
        var nginxTemplate = nginxResult.RootElement.GetProperty("template");
        nginxTemplate.GetProperty("installability").GetProperty("status").GetString().Should().Be("installable");
        var nginxInstall = nginxTemplate.GetProperty("install");
        nginxInstall.GetProperty("image").GetString().Should().Be(NginxPinnedImage);
        nginxInstall.GetProperty("service").GetProperty("containerName").GetString().Should().Be("nginx-web");
        nginxInstall.GetProperty("requiredSecrets").GetArrayLength().Should().Be(0);
        nginxInstall.GetProperty("parameters").EnumerateArray()
            .Select(parameter => parameter.GetProperty("name").GetString())
            .Should().Equal("container_name", "port");
        var nginxReadiness = nginxInstall.GetProperty("readiness");
        nginxReadiness.GetProperty("kind").GetString().Should().Be("http");
        nginxReadiness.GetProperty("port").GetInt32().Should().Be(80);
        nginxReadiness.GetProperty("path").GetString().Should().Be("/");
        nginxReadiness.GetProperty("expectedStatus").GetInt32().Should().Be(200);

        var postgresDetail = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            catalog, "postgres", CancellationToken.None);
        using var postgresEnvelope = JsonDocument.Parse(postgresDetail);
        using var postgresResult = JsonDocument.Parse(
            postgresEnvelope.RootElement.GetProperty("result").GetString()!);
        var postgresInstall = postgresResult.RootElement.GetProperty("template").GetProperty("install");
        postgresInstall.GetProperty("image").GetString().Should().Be(PostgresPinnedImage);
        postgresInstall.GetProperty("requiredSecrets").EnumerateArray()
            .Select(secret => secret.GetString())
            .Should().Equal("POSTGRES_PASSWORD");

        var homeAssistantDetail = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            catalog, "home-assistant", CancellationToken.None);
        using var homeAssistantEnvelope = JsonDocument.Parse(homeAssistantDetail);
        using var homeAssistantResult = JsonDocument.Parse(
            homeAssistantEnvelope.RootElement.GetProperty("result").GetString()!);
        var homeAssistantInstall = homeAssistantResult.RootElement.GetProperty("template").GetProperty("install");
        homeAssistantInstall.GetProperty("image").GetString().Should().Be(HomeAssistantPinnedImage);
        homeAssistantInstall.GetProperty("readiness").GetProperty("kind").GetString().Should().Be("http");
        homeAssistantInstall.GetProperty("readiness").GetProperty("port").GetInt32().Should().Be(8123);

        var n8nDetail = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            catalog, "n8n", CancellationToken.None);
        using var n8nEnvelope = JsonDocument.Parse(n8nDetail);
        using var n8nResult = JsonDocument.Parse(
            n8nEnvelope.RootElement.GetProperty("result").GetString()!);
        var n8nInstall = n8nResult.RootElement.GetProperty("template").GetProperty("install");
        n8nInstall.GetProperty("image").GetString().Should().Be(N8nPinnedImage);
        n8nInstall.GetProperty("readiness").GetProperty("path").GetString().Should().Be("/healthz");

        var portainerDetail = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            catalog, "portainer", CancellationToken.None);
        using var portainerEnvelope = JsonDocument.Parse(portainerDetail);
        using var portainerResult = JsonDocument.Parse(
            portainerEnvelope.RootElement.GetProperty("result").GetString()!);
        var portainerTemplate = portainerResult.RootElement.GetProperty("template");
        portainerTemplate.GetProperty("installability").GetProperty("status").GetString()
            .Should().Be("not_installable");
        portainerTemplate.TryGetProperty("install", out _).Should().BeFalse();
    }

    [Fact]
    public async Task PreviewTemplateInstall_ForMergedCatalogEntry_UsesPinnedImageAndDeclaredParameters()
    {
        var catalog = await LoadCatalogAsync();
        var store = new TemplateInstallPreviewStore(TimeProvider.System);

        using var parametersDocument = JsonDocument.Parse(
            """{"container_name":"nginx-alt","port":"8081"}""");
        var parameters = parametersDocument.RootElement.EnumerateObject().ToDictionary(
            property => property.Name,
            property => property.Value.Clone(),
            StringComparer.Ordinal);

        var response = await WinContainers.Service.Mcp.WincontainerTools.PreviewTemplateInstall(
            catalog, store, new NoConflictProbe(), "nginx", CancellationToken.None, parameters);

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean()
            .Should().BeTrue(envelope.RootElement.GetRawText());
        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var preview = result.RootElement;

        preview.GetProperty("templateId").GetString().Should().Be("nginx");
        preview.GetProperty("image").GetString().Should().Be(NginxPinnedImage);
        preview.GetProperty("imageDigest").GetString()
            .Should().Be("sha256:d7651a0bea498cc758e97b83fd83bfd43971169f4a5ef8009ccda1cec48813e7");

        var service = preview.GetProperty("service");
        service.GetProperty("containerName").GetString().Should().Be("nginx-alt");
        var port = service.GetProperty("ports").EnumerateArray().Single();
        port.GetProperty("container").GetInt32().Should().Be(80);
        port.GetProperty("hostPort").GetInt32().Should().Be(8081);

        preview.GetProperty("parameters").EnumerateArray()
            .Select(parameter => (parameter.GetProperty("name").GetString(), parameter.GetProperty("value").GetString()))
            .Should().Equal(("container_name", "nginx-alt"), ("port", "8081"));
        preview.GetProperty("secrets").GetArrayLength().Should().Be(0);
        preview.GetProperty("readiness").GetProperty("kind").GetString().Should().Be("http");
        preview.GetProperty("readiness").GetProperty("path").GetString().Should().Be("/");
    }

    private async Task<TemplateCatalog> LoadCatalogAsync()
    {
        var catalog = new TemplateCatalog(new TemplateCatalogOptions
        {
            CacheDirectory = _cacheDirectory,
            EnableBackgroundRefresh = false,
            TemplatesSha256 = null,
            MetadataSha256 = null,
            FetchAsync = (url, _) => Task.FromResult(
                url.EndsWith(".metadata.yaml", StringComparison.Ordinal)
                    ? "[]"
                    : PinnedCatalogEntriesWithoutInstallDefinitions),
        });
        await catalog.GetCatalogAsync();
        return catalog;
    }

    private sealed class NoConflictProbe : ITemplateInstallConflictProbe
    {
        public Task<TemplateInstallConflictProbeResult> ProbeAsync(
            TemplateInstallPlan plan,
            IReadOnlyDictionary<string, string> values,
            CancellationToken ct = default)
            => Task.FromResult(TemplateInstallConflictProbeResult.Available([]));
    }
}

using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using WinContainers.Core.Templates;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit;

/// <summary>
/// Exercises the read-only Template Discovery MCP tools at the tool seam, with the
/// shared catalog scripted so no runtime or network is involved.
/// </summary>
public class TemplateDiscoveryToolTests
{
    private const string CatalogIdentity = "wincontainer.first-party.test";
    private const string CatalogRevision = "revision-test-1";

    private const string PinnedPostgresImage =
        "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    private static TemplateCatalogEntry InstallablePostgresEntry() => new()
    {
        Name = "Postgres",
        Description = "Relational database",
        Category = "Databases",
        Image = PinnedPostgresImage,
        ContainerName = "postgres",
        Website = "https://postgresql.org",
        Install = new TemplateInstallDefinition
        {
            SchemaVersion = 1,
            TemplateId = "postgres",
            Image = PinnedPostgresImage,
            Services =
            [
                new TemplateInstallService
                {
                    Name = "db",
                    ContainerName = "postgres",
                    Ports = [new TemplateInstallPort { Container = 5432, Protocol = "tcp" }],
                    Volumes =
                    [
                        new TemplateInstallVolume
                        {
                            Name = "postgres-data",
                            ContainerPath = "/var/lib/postgresql/data",
                        },
                    ],
                },
            ],
            Parameters =
            [
                new TemplateInstallParameter
                {
                    Name = "port",
                    Label = "Host port",
                    Type = "port",
                    Target = "host_port",
                    Required = false,
                    DefaultValue = "5432",
                    ServicePort = 5432,
                },
            ],
            Secrets = [new TemplateSecretRequirement { Name = "POSTGRES_PASSWORD", Label = "PostgreSQL superuser password" }],
            Readiness = new TemplateReadinessCheck { Kind = "tcp", Port = 5432 },
        },
    };

    private static readonly TemplateCatalogEntry[] Entries =
    [
        new()
        {
            Name = "Postgres",
            Description = "Relational database",
            Category = "Databases",
            Image = "postgres:16",
            Compose = "services:\n  db:\n    image: postgres:16\n    environment:\n      POSTGRES_PASSWORD: postgres",
            ContainerName = "postgres",
            Website = "https://postgresql.org",
        },
        new()
        {
            Name = "Home Assistant",
            Description = "Home automation platform",
            Category = "Home",
            Image = "ghcr.io/home-assistant/home-assistant:stable",
            Compose = "services:\n  homeassistant:\n    image: ghcr.io/home-assistant/home-assistant:stable",
            ContainerName = "homeassistant",
            Website = "https://home-assistant.io",
        },
    ];

    private static FakeTemplateCatalog CreateCatalog(IReadOnlyDictionary<string, TemplateMetadataEntry>? metadata = null)
        => new(Entries, metadata);

    [Fact]
    public async Task SearchTemplates_WithNoQuery_ReturnsEveryEntryWithStableIds()
    {
        var response = await WinContainers.Service.Mcp.WincontainerTools.SearchTemplates(
            CreateCatalog(), CancellationToken.None);

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var catalog = result.RootElement.GetProperty("catalog");
        catalog.GetProperty("identity").GetString().Should().Be(CatalogIdentity);
        catalog.GetProperty("revision").GetString().Should().Be(CatalogRevision);

        var templates = result.RootElement.GetProperty("templates").EnumerateArray().ToArray();
        templates.Should().HaveCount(2);
        templates.Select(t => t.GetProperty("id").GetString())
            .Should().BeEquivalentTo(["postgres", "home-assistant"]);
        templates.Should().OnlyContain(t =>
            t.GetProperty("installability").GetProperty("status").GetString() == "not_installable");
    }

    [Theory]
    [InlineData("postgres", "Postgres")]
    [InlineData("automation", "Home Assistant")]
    [InlineData("databases", "Postgres")]
    public async Task SearchTemplates_MatchesNameDescriptionAndCategory(string query, string expectedName)
    {
        var response = await WinContainers.Service.Mcp.WincontainerTools.SearchTemplates(
            CreateCatalog(), CancellationToken.None, query);

        using var envelope = JsonDocument.Parse(response);
        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var templates = result.RootElement.GetProperty("templates").EnumerateArray().ToArray();

        templates.Should().ContainSingle();
        templates[0].GetProperty("name").GetString().Should().Be(expectedName);
    }

    [Fact]
    public async Task SearchTemplates_FiltersByCategoryCaseInsensitively()
    {
        var response = await WinContainers.Service.Mcp.WincontainerTools.SearchTemplates(
            CreateCatalog(), CancellationToken.None, category: "home");

        using var envelope = JsonDocument.Parse(response);
        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var templates = result.RootElement.GetProperty("templates").EnumerateArray().ToArray();

        templates.Should().ContainSingle();
        templates[0].GetProperty("id").GetString().Should().Be("home-assistant");
    }

    [Theory]
    [InlineData("ghcr.io")]
    [InlineData("stable")]
    public async Task SearchTemplates_MatchesTheTemplateImage(string query)
    {
        var response = await WinContainers.Service.Mcp.WincontainerTools.SearchTemplates(
            CreateCatalog(), CancellationToken.None, query);

        using var envelope = JsonDocument.Parse(response);
        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var templates = result.RootElement.GetProperty("templates").EnumerateArray().ToArray();

        templates.Should().ContainSingle();
        templates[0].GetProperty("name").GetString().Should().Be("Home Assistant");
    }

    [Fact]
    public async Task SearchTemplates_WithUnmatchedQuery_ReturnsAnEmptySuccess()
    {
        var response = await WinContainers.Service.Mcp.WincontainerTools.SearchTemplates(
            CreateCatalog(), CancellationToken.None, "no-such-template");

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        result.RootElement.GetProperty("count").GetInt32().Should().Be(0);
        result.RootElement.GetProperty("templates").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task GetTemplate_ByStableId_ReturnsTheNormalizedEntry()
    {
        var metadata = new Dictionary<string, TemplateMetadataEntry>(StringComparer.Ordinal)
        {
            ["Home Assistant"] = new()
            {
                Name = "Home Assistant",
                Verification = new VerificationInfo { Status = "verified", Source = "runtime-test" },
                DocumentationUrls = ["https://home-assistant.io/docs"],
            },
        };

        var response = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            CreateCatalog(metadata), "home-assistant", CancellationToken.None);

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        result.RootElement.GetProperty("catalog").GetProperty("revision").GetString().Should().Be(CatalogRevision);

        var template = result.RootElement.GetProperty("template");
        template.GetProperty("id").GetString().Should().Be("home-assistant");
        template.GetProperty("name").GetString().Should().Be("Home Assistant");
        template.GetProperty("description").GetString().Should().Be("Home automation platform");
        template.GetProperty("category").GetString().Should().Be("Home");
        template.GetProperty("website").GetString().Should().Be("https://home-assistant.io");
        template.GetProperty("verification").GetProperty("status").GetString().Should().Be("verified");
        template.GetProperty("verification").GetProperty("source").GetString().Should().Be("runtime-test");
        template.GetProperty("installability").GetProperty("status").GetString().Should().Be("not_installable");
        template.GetProperty("installability").GetProperty("reason").GetString().Should().NotBeNullOrWhiteSpace();
        template.GetProperty("documentationUrls").EnumerateArray()
            .Select(url => url.GetString()).Should().Equal("https://home-assistant.io/docs");
    }

    [Fact]
    public async Task GetTemplate_ReturnsSetupNotesAndASafeAccessSummary()
    {
        var metadata = new Dictionary<string, TemplateMetadataEntry>(StringComparer.Ordinal)
        {
            ["Home Assistant"] = new()
            {
                Name = "Home Assistant",
                SetupNotes =
                [
                    "Open the dashboard once the container reports ready.",
                    "Complete the onboarding wizard on first launch.",
                ],
                Access = new AccessInfo
                {
                    Urls = ["http://localhost:8123"],
                    Ports =
                    [
                        new PortInfo
                        {
                            Service = "homeassistant",
                            Host = 8123,
                            Container = 8123,
                            Protocol = "tcp",
                            Url = "http://localhost:8123",
                        },
                    ],
                },
            },
        };

        var response = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            CreateCatalog(metadata), "home-assistant", CancellationToken.None);

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var template = result.RootElement.GetProperty("template");

        template.GetProperty("setupNotes").EnumerateArray().Select(note => note.GetString()).Should().Equal(
            "Open the dashboard once the container reports ready.",
            "Complete the onboarding wizard on first launch.");

        var access = template.GetProperty("access");
        access.GetProperty("urls").EnumerateArray().Select(url => url.GetString())
            .Should().Equal("http://localhost:8123");

        var port = access.GetProperty("ports").EnumerateArray().Single();
        port.GetProperty("service").GetString().Should().Be("homeassistant");
        port.GetProperty("host").GetInt32().Should().Be(8123);
        port.GetProperty("container").GetInt32().Should().Be(8123);
        port.GetProperty("protocol").GetString().Should().Be("tcp");
        port.GetProperty("url").GetString().Should().Be("http://localhost:8123");
    }

    [Fact]
    public async Task GetTemplate_WithholdsEverySetupNoteThatDocumentsACredentialInline()
    {
        var metadata = new Dictionary<string, TemplateMetadataEntry>(StringComparer.Ordinal)
        {
            ["Home Assistant"] = new()
            {
                Name = "Home Assistant",
                SetupNotes =
                [
                    "Open the dashboard once the container reports ready.",
                    "The configured password is admin.",
                    "Root password is root",
                    "MYSQL_PASSWORD is a literal demo credential.",
                    "Set the API key: sk-live-1234",
                    "Make sure the device is on the same subnet.",
                ],
            },
        };

        var response = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            CreateCatalog(metadata), "home-assistant", CancellationToken.None);

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var notes = result.RootElement.GetProperty("template")
            .GetProperty("setupNotes").EnumerateArray().Select(note => note.GetString()).ToArray();

        notes.Should().HaveCount(6);
        notes[0].Should().Be("Open the dashboard once the container reports ready.");
        notes[5].Should().Be("Make sure the device is on the same subnet.");
        notes[1..5].Should().OnlyContain(note => note!.Contains("withheld", StringComparison.Ordinal));

        var published = string.Join('\n', notes);
        published.Should().NotContain("admin").And.NotContain("root")
            .And.NotContain("demo").And.NotContain("sk-live");
    }

    [Fact]
    public async Task GetTemplate_WithUnknownId_ReturnsAStructuredNotFoundFailure()
    {
        var response = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            CreateCatalog(), "does-not-exist", CancellationToken.None);

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        envelope.RootElement.GetProperty("result").ValueKind.Should().Be(JsonValueKind.Null);
        envelope.RootElement.GetProperty("failure").GetProperty("reason").GetString()
            .Should().Be("template_not_found");
        envelope.RootElement.GetProperty("failure").GetProperty("templateId").GetString()
            .Should().Be("does-not-exist");
    }

    [Fact]
    public async Task Discovery_NeverReturnsComposeEnvironmentCredentialsOrHostPaths()
    {
        var entries = new TemplateCatalogEntry[]
        {
            new()
            {
                Name = "Postgres",
                Description = "Relational database",
                Category = "Databases",
                Image = "postgres:16",
                Compose = "services:\n  db:\n    image: postgres:16\n    environment:\n      POSTGRES_PASSWORD: postgres",
                ContainerName = "postgres",
                Website = "https://postgresql.org",
            },
            new()
            {
                Name = "Portainer",
                Description = "Container management UI",
                Category = "Management",
                Image = "portainer/portainer-ce:latest",
                Compose = "services:\n  portainer:\n    volumes:\n      - /var/run/docker.sock:/var/run/docker.sock",
                ContainerName = "portainer",
                Website = "https://portainer.io",
            },
        };
        var metadata = new Dictionary<string, TemplateMetadataEntry>(StringComparer.Ordinal)
        {
            ["Postgres"] = new()
            {
                Name = "Postgres",
                Environment = [new EnvironmentVar { Service = "db", Name = "POSTGRES_PASSWORD", RawValue = "demo-password-123" }],
                Credentials = [new CredentialInfo { Service = "db", Name = "POSTGRES_PASSWORD", Value = "demo-password-123" }],
            },
            ["Portainer"] = new() { Name = "Portainer" },
        };
        var catalog = new FakeTemplateCatalog(entries, metadata);

        var search = await WinContainers.Service.Mcp.WincontainerTools.SearchTemplates(
            catalog, CancellationToken.None);
        var detail = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            catalog, "postgres", CancellationToken.None);
        var portainer = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            catalog, "portainer", CancellationToken.None);

        foreach (var response in new[] { search, detail, portainer })
        {
            response.Should().NotContain("POSTGRES_PASSWORD");
            response.Should().NotContain("demo-password-123");
            response.Should().NotContain("services:");
            response.Should().NotContain("/var/run/docker.sock");
        }
    }

    [Fact]
    public async Task SearchTemplates_ReportsInstallableOnlyWhenTheEntryDeclaresAValidDefinition()
    {
        var catalog = new FakeTemplateCatalog(
            [InstallablePostgresEntry(), Entries[1]],
            metadata: null);

        var response = await WinContainers.Service.Mcp.WincontainerTools.SearchTemplates(
            catalog, CancellationToken.None);

        using var envelope = JsonDocument.Parse(response);
        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var templates = result.RootElement.GetProperty("templates").EnumerateArray().ToArray();

        var postgres = templates.Single(t => t.GetProperty("id").GetString() == "postgres");
        postgres.GetProperty("installability").GetProperty("status").GetString().Should().Be("installable");
        postgres.GetProperty("installability").GetProperty("reason").GetString().Should().NotBeNullOrWhiteSpace();

        var homeAssistant = templates.Single(t => t.GetProperty("id").GetString() == "home-assistant");
        homeAssistant.GetProperty("installability").GetProperty("status").GetString().Should().Be("not_installable");
        homeAssistant.GetProperty("installability").GetProperty("reason").GetString().Should().Contain("install");
    }

    [Fact]
    public async Task GetTemplate_ForAnInstallableEntry_ExposesParameterMetadataAndSecretNamesOnly()
    {
        var metadata = new Dictionary<string, TemplateMetadataEntry>(StringComparer.Ordinal)
        {
            ["Postgres"] = new()
            {
                Name = "Postgres",
                Credentials = [new CredentialInfo { Service = "db", Name = "POSTGRES_PASSWORD", Value = "demo-password-123" }],
            },
        };

        var response = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
            new FakeTemplateCatalog([InstallablePostgresEntry()], metadata), "postgres", CancellationToken.None);

        using var envelope = JsonDocument.Parse(response);
        envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();

        using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
        var template = result.RootElement.GetProperty("template");
        template.GetProperty("installability").GetProperty("status").GetString().Should().Be("installable");

        var install = template.GetProperty("install");
        install.GetProperty("image").GetString().Should().Be(PinnedPostgresImage);
        install.GetProperty("service").GetProperty("containerName").GetString().Should().Be("postgres");
        install.GetProperty("readiness").GetProperty("kind").GetString().Should().Be("tcp");
        install.GetProperty("requiredSecrets").EnumerateArray().Select(name => name.GetString())
            .Should().Equal("POSTGRES_PASSWORD");

        var parameter = install.GetProperty("parameters").EnumerateArray().Single();
        parameter.GetProperty("name").GetString().Should().Be("port");
        parameter.GetProperty("type").GetString().Should().Be("port");
        parameter.GetProperty("target").GetString().Should().Be("host_port");
        parameter.GetProperty("required").GetBoolean().Should().BeFalse();
        parameter.GetProperty("default").GetString().Should().Be("5432");

        response.Should().NotContain("demo-password-123");
        response.Should().NotContain("services:");
        response.Should().NotContain("/var/run/docker.sock");
    }

    [Fact]
    public async Task BundledSeeds_ReportValidatedInstallDefinitions_AndPortainerNotInstallable()
    {
        var cacheDirectory = Path.Combine(
            AppContext.BaseDirectory,
            "template-discovery-seed-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cacheDirectory);

        try
        {
            var catalog = new TemplateCatalog(new TemplateCatalogOptions
            {
                CacheDirectory = cacheDirectory,
                EnableBackgroundRefresh = false,
                FetchAsync = (_, _) => throw new HttpRequestException("offline"),
            });

            var search = await WinContainers.Service.Mcp.WincontainerTools.SearchTemplates(
                catalog, CancellationToken.None);

            using var envelope = JsonDocument.Parse(search);
            using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
            var templates = result.RootElement.GetProperty("templates").EnumerateArray().ToArray();

            templates.Should().HaveCount(6);
            templates.Should().OnlyContain(t =>
                t.GetProperty("installability").GetProperty("reason").GetString()!.Length > 0);

            var installableIds = templates
                .Where(t => t.GetProperty("installability").GetProperty("status").GetString() == "installable")
                .Select(t => t.GetProperty("id").GetString())
                .ToArray();
            installableIds.Should().BeEquivalentTo(["nginx", "redis", "postgres", "home-assistant", "n8n"]);

            templates.Single(t => t.GetProperty("id").GetString() == "portainer")
                .GetProperty("installability").GetProperty("status").GetString().Should().Be("not_installable");

            var detail = await WinContainers.Service.Mcp.WincontainerTools.GetTemplate(
                catalog, "postgres", CancellationToken.None);

            foreach (var response in new[] { search, detail })
            {
                response.Should().NotContain("POSTGRES_PASSWORD: postgres");
                response.Should().NotContain("password: postgres");
                response.Should().NotContain("services:");
                response.Should().NotContain("/var/run/docker.sock");
            }
        }
        finally
        {
            if (Directory.Exists(cacheDirectory))
                Directory.Delete(cacheDirectory, recursive: true);
        }
    }

    [Fact]
    public void TemplateDiscoveryTools_DoNotRequireTheWslcDriver()
    {
        var toolType = typeof(WinContainers.Service.Mcp.WincontainerTools);

        foreach (var toolName in new[] { "SearchTemplates", "GetTemplate" })
        {
            var method = toolType.GetMethod(toolName, BindingFlags.Public | BindingFlags.Static);
            method.Should().NotBeNull($"{toolName} must exist on the MCP tool type");
            method!.GetParameters().Should().NotContain(
                parameter => typeof(IWslcDriver).IsAssignableFrom(parameter.ParameterType),
                $"{toolName} must be read-only and never touch the WSLC runtime");
        }
    }

    private sealed class FakeTemplateCatalog(
        IReadOnlyList<TemplateCatalogEntry> entries,
        IReadOnlyDictionary<string, TemplateMetadataEntry>? metadata)
        : ITemplateCatalog
    {
        private TemplateCatalogSnapshot? _snapshot;

        public string CatalogIdentity => TemplateDiscoveryToolTests.CatalogIdentity;

        public TemplateCatalogSnapshot? CurrentSnapshot => _snapshot;

        public Task<TemplateCatalogSnapshot> GetCatalogAsync(CancellationToken cancellationToken = default)
        {
            _snapshot ??= new TemplateCatalogSnapshot(CatalogIdentity, CatalogRevision, entries);
            return Task.FromResult(_snapshot);
        }

        public Task<TemplateCatalogSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
            => GetCatalogAsync(cancellationToken);

        public Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> GetMetadataAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(metadata ?? new Dictionary<string, TemplateMetadataEntry>());

        public Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> RefreshMetadataAsync(CancellationToken cancellationToken = default)
            => GetMetadataAsync(cancellationToken);
    }
}

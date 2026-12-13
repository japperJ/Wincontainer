using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using WinContainers.Core.Templates;
using WinContainers.Runtime;
using WinContainers.Service.Host;
using WinContainers.Service.Mcp;
using WinContainers.Service.Templates;

namespace WinContainers.Tests.Integration;

[Collection(ServiceHostCollection.Name)]
public class TemplateToolsTests : ServiceHostTestBase
{
    private const string ExpectedPostgresDigest =
        "sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    [Fact]
    public async Task ServiceHost_ShouldExposeTemplateDiscoveryToolsSharingTheCatalogIdentity()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        var app = ServiceHost.Build(Array.Empty<string>());

        try
        {
            var catalog = app.Services.GetRequiredService<ITemplateCatalog>();
            var snapshot = await catalog.GetCatalogAsync();
            await catalog.GetMetadataAsync();

            await app.StartAsync();

            var localAddress = CreateLoopbackUri(app.Urls.First());
            using var client = new HttpClient { BaseAddress = localAddress };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            await InitializeMcpAsync(client);

            using var listResponse = await client.PostAsync("/mcp", CreateMcpToolsListRequest());
            var listBody = await listResponse.Content.ReadAsStringAsync();
            var listDataLine = listBody.Split('\n').First(line => line.StartsWith("data: ", StringComparison.Ordinal));
            using var listDocument = JsonDocument.Parse(listDataLine["data: ".Length..]);
            var tools = listDocument.RootElement.GetProperty("result").GetProperty("tools");

            var searchTool = tools.EnumerateArray()
                .Single(tool => tool.GetProperty("name").GetString() == "search_templates");
            var searchProperties = searchTool.GetProperty("inputSchema").GetProperty("properties");
            searchProperties.TryGetProperty("query", out _).Should().BeTrue();
            searchProperties.TryGetProperty("category", out _).Should().BeTrue();
            if (searchTool.GetProperty("inputSchema").TryGetProperty("required", out var searchRequired))
            {
                searchRequired.EnumerateArray().Select(value => value.GetString())
                    .Should().NotContain(["query", "category"]);
            }

            var getTool = tools.EnumerateArray()
                .Single(tool => tool.GetProperty("name").GetString() == "get_template");
            var getProperties = getTool.GetProperty("inputSchema").GetProperty("properties");
            getProperties.TryGetProperty("templateId", out var templateIdProperty).Should().BeTrue();
            templateIdProperty.GetProperty("type").GetString().Should().Be("string");
            getTool.GetProperty("inputSchema").GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).Should().Contain("templateId");

            using var callResponse = await client.PostAsync(
                "/mcp",
                CreateMcpToolCallRequest("search_templates", new { }));
            var text = ExtractMcpText(await callResponse.Content.ReadAsStringAsync());

            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
            var reportedCatalog = result.RootElement.GetProperty("catalog");
            reportedCatalog.GetProperty("identity").GetString().Should().Be(catalog.CatalogIdentity);
            reportedCatalog.GetProperty("revision").GetString().Should().Be(snapshot.Revision);
            result.RootElement.GetProperty("count").GetInt32().Should().Be(snapshot.Entries.Count);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldPreviewTemplateInstallWithoutTouchingTheRuntime()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var driver = new IntegrationRecordingDriver();
        var cacheDirectory = Path.Combine(Path.GetTempPath(), "wincontainers-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cacheDirectory);

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        var app = ServiceHost.Build(
            [],
            null,
            driver,
            new TemplateCatalogOptions
            {
                TemplatesUrl = "http://127.0.0.1:1/templates.yaml",
                MetadataUrl = "http://127.0.0.1:1/templates.metadata.yaml",
                CacheDirectory = cacheDirectory,
                RequestTimeout = TimeSpan.FromSeconds(2),
                EnableBackgroundRefresh = false,
            });

        try
        {
            await app.StartAsync();

            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            await InitializeMcpAsync(client);

            using var listResponse = await client.PostAsync("/mcp", CreateMcpToolsListRequest());
            var listBody = await listResponse.Content.ReadAsStringAsync();
            var listDataLine = listBody.Split('\n').First(line => line.StartsWith("data: ", StringComparison.Ordinal));
            using var listDocument = JsonDocument.Parse(listDataLine["data: ".Length..]);
            var previewTool = listDocument.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
                .Single(tool => tool.GetProperty("name").GetString() == "preview_template_install");

            var previewProperties = previewTool.GetProperty("inputSchema").GetProperty("properties");
            previewProperties.TryGetProperty("templateId", out var templateIdProperty).Should().BeTrue();
            templateIdProperty.GetProperty("type").GetString().Should().Be("string");
            previewProperties.TryGetProperty("parameters", out _).Should().BeTrue();
            previewTool.GetProperty("inputSchema").GetProperty("required").EnumerateArray()
                .Select(value => value.GetString()).Should().Contain("templateId");

            using var callResponse = await client.PostAsync(
                "/mcp",
                CreateMcpToolCallRequest(
                    "preview_template_install",
                    new { templateId = "postgres", parameters = new { port = "5544" } }));
            var text = ExtractMcpText(await callResponse.Content.ReadAsStringAsync());

            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean()
                .Should().BeTrue(envelope.RootElement.GetRawText());

            using var result = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
            var preview = result.RootElement;
            preview.GetProperty("templateId").GetString().Should().Be("postgres");
            preview.GetProperty("image").GetString().Should().StartWith("postgres:16@sha256:");
            preview.GetProperty("createdAt").GetDateTimeOffset()
                .Should().BeBefore(preview.GetProperty("expiresAt").GetDateTimeOffset());
            preview.GetProperty("service").GetProperty("ports").EnumerateArray().Single()
                .GetProperty("hostPort").GetInt32().Should().Be(5544);
            preview.GetProperty("secrets").EnumerateArray()
                .Select(secret => secret.GetProperty("name").GetString())
                .Should().Equal("POSTGRES_PASSWORD");
            preview.GetProperty("secrets").EnumerateArray()
                .Select(secret => secret.EnumerateObject().Select(property => property.Name).ToArray())
                .Should().OnlyContain(names => names.Length == 2 && names.Contains("name") && names.Contains("label"));

            var store = app.Services.GetRequiredService<ITemplateInstallPreviewStore>();
            var consumed = store.Consume(
                preview.GetProperty("previewId").GetString()!,
                preview.GetProperty("catalog").GetProperty("revision").GetString()!);
            consumed.Status.Should().Be(TemplateInstallPreviewConsumeStatus.Consumed);
            store.Consume(
                preview.GetProperty("previewId").GetString()!,
                preview.GetProperty("catalog").GetProperty("revision").GetString()!).Status
                .Should().Be(TemplateInstallPreviewConsumeStatus.NotFound);

            driver.PullImageCalls.Should().Be(0);
            driver.RunContainerCalls.Should().Be(0);
            driver.CreateVolumeCalls.Should().Be(0);
            driver.RemoveContainerCalls.Should().Be(0);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
            if (Directory.Exists(cacheDirectory))
            {
                Directory.Delete(cacheDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldInstallAnApprovedPreviewWithExactDigestProtectedConfigAndProvenance()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var driver = new IntegrationRecordingDriver();
        var root = Path.Combine(Path.GetTempPath(), "wincontainers-tests", Guid.NewGuid().ToString("N"));
        var cacheDirectory = Path.Combine(root, "cache");
        var configDirectory = Path.Combine(root, "config");
        Directory.CreateDirectory(configDirectory);
        const string SecretValue = "integration-postgres-secret-4c1f";
        var configStore = new ContainerConfigFileStore(configDirectory, new DpapiContainerConfigProtector());

        // success requires a stably running container and a Readiness Check that did not fail, so the
        // declared host port needs something listening on it.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var hostPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var accepting = new CancellationTokenSource();
        var acceptor = AcceptConnectionsAsync(listener, accepting.Token);

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);

        var app = ServiceHost.Build(
            [],
            null,
            driver,
            new TemplateCatalogOptions
            {
                TemplatesUrl = "http://127.0.0.1:1/templates.yaml",
                MetadataUrl = "http://127.0.0.1:1/templates.metadata.yaml",
                CacheDirectory = cacheDirectory,
                RequestTimeout = TimeSpan.FromSeconds(2),
                EnableBackgroundRefresh = false,
            },
            configStore);

        try
        {
            await app.StartAsync();
            var endpoint = CreateLoopbackUri(app.Urls.First()).ToString().TrimEnd('/');
            using var httpClient = new HttpClient();
            var transport = new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = new Uri($"{endpoint}/mcp") },
                httpClient,
                NullLoggerFactory.Instance,
                ownsHttpClient: false);
            await using var client = await McpClient.CreateAsync(
                transport,
                new McpClientOptions
                {
                    ProtocolVersion = "2025-11-25",
                    ClientInfo = new Implementation { Name = "WinContainers.Tests", Version = "1.0" },
                    Capabilities = new ClientCapabilities
                    {
                        Elicitation = new ElicitationCapability { Form = new FormElicitationCapability() }
                    },
                    Handlers = new McpClientHandlers
                    {
                        ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult
                        {
                            Action = "accept",
                            Content = new Dictionary<string, JsonElement>
                            {
                                ["Allow"] = JsonSerializer.SerializeToElement("allow"),
                                ["POSTGRES_PASSWORD"] = JsonSerializer.SerializeToElement(SecretValue),
                            }
                        })
                    }
                },
                NullLoggerFactory.Instance);

            var previewCall = await client.CallToolAsync(
                "preview_template_install",
                new Dictionary<string, object?>
                {
                    ["templateId"] = "postgres",
                    ["parameters"] = new Dictionary<string, object?> { ["port"] = hostPort.ToString(CultureInfo.InvariantCulture) },
                });
            var previewText = previewCall.Content.OfType<TextContentBlock>().Single().Text;
            using var previewEnvelope = JsonDocument.Parse(previewText);
            previewEnvelope.RootElement.GetProperty("success").GetBoolean()
                .Should().BeTrue(previewText);
            using var previewDocument = JsonDocument.Parse(
                previewEnvelope.RootElement.GetProperty("result").GetString()!);
            var preview = previewDocument.RootElement;
            var previewId = preview.GetProperty("previewId").GetString()!;
            var pinnedImage = preview.GetProperty("image").GetString()!;

            var installCall = await client.CallToolAsync(
                "install_template",
                new Dictionary<string, object?> { ["previewId"] = previewId });
            var installText = installCall.Content.OfType<TextContentBlock>().Single().Text;

            installCall.IsError.Should().NotBeTrue(installText);
            installText.Should().NotContain(SecretValue);

            using var installEnvelope = JsonDocument.Parse(installText);
            installEnvelope.RootElement.GetProperty("success").GetBoolean()
                .Should().BeTrue(installText);
            installEnvelope.RootElement.GetProperty("tool").GetString().Should().Be("install_template");
            using var installDocument = JsonDocument.Parse(
                installEnvelope.RootElement.GetProperty("result").GetString()!);
            var installed = installDocument.RootElement;

            installed.GetProperty("containerName").GetString().Should().Be("postgres");
            installed.GetProperty("templateId").GetString().Should().Be("postgres");
            installed.GetProperty("image").GetString().Should().Be(pinnedImage);
            installed.GetProperty("imageDigest").GetString().Should().Be(ExpectedPostgresDigest);
            installed.GetProperty("provenanceRecorded").GetBoolean().Should().BeTrue();

            // The Readiness Check really ran against the mapped host port. The listener below accepts
            // the connection, so a stably running container plus a passed check is a complete success.
            var readiness = installed.GetProperty("readiness");
            readiness.GetProperty("executed").GetBoolean().Should().BeTrue();
            readiness.GetProperty("kind").GetString().Should().Be("tcp");
            readiness.GetProperty("port").GetInt32().Should().Be(5432);
            readiness.GetProperty("hostPort").GetInt32().Should().Be(hostPort);
            var readinessOutcome = readiness.GetProperty("outcome").GetString();
            readinessOutcome.Should().Be("passed", installText);
            readiness.GetProperty("ready").GetBoolean().Should().BeTrue();
            readiness.GetProperty("containerStableRunning").GetBoolean().Should().BeTrue();
            readiness.GetProperty("detail").GetString().Should().NotBeNullOrWhiteSpace();

            installed.GetProperty("lastCompletedStep").GetString().Should().Be("readiness_checked");
            installed.GetProperty("provenance").GetProperty("readinessKind").GetString().Should().Be("tcp");
            installed.GetProperty("provenance").GetProperty("readinessOutcome").GetString()
                .Should().Be(readinessOutcome);
            installed.GetProperty("provenance").GetProperty("secretNames").EnumerateArray()
                .Select(name => name.GetString()).Should().Equal("POSTGRES_PASSWORD");
            installed.GetProperty("provenance").GetProperty("previewId").GetString().Should().Be(previewId);
            installed.GetProperty("provenance").GetProperty("outcome").GetString().Should().Be("installed");

            // The secret reaches wslc.exe run as --env KEY=value, so it is visible in local process
            // listings. That exposure is warned about and never repeated in the response, the logs
            // or provenance, and the composed command line is never echoed back.
            var warnings = installed.GetProperty("warnings");
            warnings.EnumerateArray().Select(warning => warning.GetProperty("code").GetString())
                .Should().Contain("secret_visible_in_process_arguments");
            installText.Should().NotContain($"POSTGRES_PASSWORD={SecretValue}");
            installText.Should().NotContain("wslc.exe");
            installed.GetProperty("logs").GetString().Should().NotContain(SecretValue);
            installed.GetProperty("logs").GetString().Should().NotContain("wslc");

            driver.PullImageCalls.Should().Be(1);
            driver.PulledImages.Single().Should().Be(pinnedImage);
            driver.CreateVolumeCalls.Should().Be(1);
            driver.RunContainerCalls.Should().Be(1);

            var run = driver.RunInvocations.Single();
            run.Image.Should().Be(pinnedImage);
            run.Name.Should().Be("postgres");
            run.Ports.Should().Equal($"127.0.0.1:{hostPort}:5432/tcp");
            run.Volumes.Should().Equal("postgres-data:/var/lib/postgresql/data");
            run.Env.Should().Contain($"POSTGRES_PASSWORD={SecretValue}");

            var persisted = configStore.Load("postgres");
            persisted.Should().NotBeNull();
            persisted!.Image.Should().Be(pinnedImage);
            persisted.Env.Should().Contain($"POSTGRES_PASSWORD={SecretValue}");
            var configText = File.ReadAllText(configStore.GetFilePath("postgres"));
            configText.Should().NotContain(SecretValue);
            configText.Should().NotContain("POSTGRES_PASSWORD");

            var provenanceCall = await client.CallToolAsync(
                "get_template_provenance",
                new Dictionary<string, object?> { ["containerName"] = "postgres" });
            var provenanceText = provenanceCall.Content.OfType<TextContentBlock>().Single().Text;
            provenanceText.Should().NotContain(SecretValue);
            provenanceText.Should().NotContain($"POSTGRES_PASSWORD={SecretValue}");

            using var provenanceEnvelope = JsonDocument.Parse(provenanceText);
            provenanceEnvelope.RootElement.GetProperty("success").GetBoolean()
                .Should().BeTrue(provenanceText);
            using var provenanceDocument = JsonDocument.Parse(
                provenanceEnvelope.RootElement.GetProperty("result").GetString()!);
            var provenance = provenanceDocument.RootElement;
            provenance.GetProperty("templateId").GetString().Should().Be("postgres");
            provenance.GetProperty("imageDigest").GetString().Should().Be(ExpectedPostgresDigest);
            provenance.GetProperty("previewId").GetString().Should().Be(previewId);
            provenance.GetProperty("containerName").GetString().Should().Be("postgres");
            provenance.GetProperty("secretNames").EnumerateArray()
                .Select(name => name.GetString()).Should().Equal("POSTGRES_PASSWORD");

            var replayCall = await client.CallToolAsync(
                "install_template",
                new Dictionary<string, object?> { ["previewId"] = previewId });
            var replayText = replayCall.Content.OfType<TextContentBlock>().Single().Text;
            using var replayEnvelope = JsonDocument.Parse(replayText);
            replayEnvelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(replayText);
            replayEnvelope.RootElement.GetProperty("failure").GetProperty("reason").GetString()
                .Should().Be("invalid_preview");
            driver.PullImageCalls.Should().Be(1);
            driver.RunContainerCalls.Should().Be(1);
        }
        finally
        {
            await accepting.CancelAsync();
            listener.Stop();
            await acceptor;
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static async Task AcceptConnectionsAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                return;
            }
        }
    }

    [Theory]
    [InlineData("decline")]
    [InlineData("cancel")]
    [InlineData("missing-secret")]
    public async Task ServiceHost_ShouldInstallNothingWhenTemplateInstallApprovalIsNotGranted(string outcome)
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var driver = new IntegrationRecordingDriver();
        var root = Path.Combine(Path.GetTempPath(), "wincontainers-tests", Guid.NewGuid().ToString("N"));
        var cacheDirectory = Path.Combine(root, "cache");
        var configDirectory = Path.Combine(root, "config");
        Directory.CreateDirectory(configDirectory);
        const string SecretValue = "integration-postgres-secret-4c1f";
        var configStore = new ContainerConfigFileStore(configDirectory, new DpapiContainerConfigProtector());

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);

        var app = ServiceHost.Build(
            [],
            null,
            driver,
            new TemplateCatalogOptions
            {
                TemplatesUrl = "http://127.0.0.1:1/templates.yaml",
                MetadataUrl = "http://127.0.0.1:1/templates.metadata.yaml",
                CacheDirectory = cacheDirectory,
                RequestTimeout = TimeSpan.FromSeconds(2),
                EnableBackgroundRefresh = false,
            },
            configStore);

        try
        {
            await app.StartAsync();
            var endpoint = CreateLoopbackUri(app.Urls.First()).ToString().TrimEnd('/');
            using var httpClient = new HttpClient();
            var transport = new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = new Uri($"{endpoint}/mcp") },
                httpClient,
                NullLoggerFactory.Instance,
                ownsHttpClient: false);
            await using var client = await McpClient.CreateAsync(
                transport,
                new McpClientOptions
                {
                    ProtocolVersion = "2025-11-25",
                    ClientInfo = new Implementation { Name = "WinContainers.Tests", Version = "1.0" },
                    Capabilities = new ClientCapabilities
                    {
                        Elicitation = new ElicitationCapability { Form = new FormElicitationCapability() }
                    },
                    Handlers = new McpClientHandlers
                    {
                        ElicitationHandler = (_, _) => outcome switch
                        {
                            "decline" => ValueTask.FromResult(new ElicitResult
                            {
                                Action = "decline",
                                Content = new Dictionary<string, JsonElement>
                                {
                                    ["Allow"] = JsonSerializer.SerializeToElement("deny"),
                                }
                            }),
                            "cancel" => ValueTask.FromResult(new ElicitResult { Action = "cancel" }),
                            _ => ValueTask.FromResult(new ElicitResult
                            {
                                Action = "accept",
                                Content = new Dictionary<string, JsonElement>
                                {
                                    ["Allow"] = JsonSerializer.SerializeToElement("allow"),
                                }
                            })
                        }
                    }
                },
                NullLoggerFactory.Instance);

            var previewCall = await client.CallToolAsync(
                "preview_template_install",
                new Dictionary<string, object?> { ["templateId"] = "postgres" });
            var previewText = previewCall.Content.OfType<TextContentBlock>().Single().Text;
            using var previewEnvelope = JsonDocument.Parse(previewText);
            using var previewDocument = JsonDocument.Parse(
                previewEnvelope.RootElement.GetProperty("result").GetString()!);
            var previewId = previewDocument.RootElement.GetProperty("previewId").GetString()!;

            var installCall = await client.CallToolAsync(
                "install_template",
                new Dictionary<string, object?> { ["previewId"] = previewId });
            var installText = installCall.Content.OfType<TextContentBlock>().Single().Text;

            installCall.IsError.Should().NotBeTrue(installText);
            installText.Should().NotContain(SecretValue);
            using var installEnvelope = JsonDocument.Parse(installText);
            installEnvelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(installText);

            var reason = installEnvelope.RootElement.GetProperty("failure").GetProperty("reason").GetString();
            reason.Should().Be(outcome == "missing-secret" ? "missing_secret" : "human_approval_denied");

            driver.PullImageCalls.Should().Be(0);
            driver.CreateVolumeCalls.Should().Be(0);
            driver.RunContainerCalls.Should().Be(0);
            configStore.Load("postgres").Should().BeNull();

            var replayCall = await client.CallToolAsync(
                "install_template",
                new Dictionary<string, object?> { ["previewId"] = previewId });
            var replayText = replayCall.Content.OfType<TextContentBlock>().Single().Text;
            using var replayEnvelope = JsonDocument.Parse(replayText);
            replayEnvelope.RootElement.GetProperty("failure").GetProperty("reason").GetString()
                .Should().Be("invalid_preview");
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldFailClosedOnTemplateInstallWhenTheClientCannotElicit()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var driver = new IntegrationRecordingDriver();
        var root = Path.Combine(Path.GetTempPath(), "wincontainers-tests", Guid.NewGuid().ToString("N"));
        var cacheDirectory = Path.Combine(root, "cache");
        var configDirectory = Path.Combine(root, "config");
        Directory.CreateDirectory(configDirectory);
        var configStore = new ContainerConfigFileStore(configDirectory, new DpapiContainerConfigProtector());

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);

        var app = ServiceHost.Build(
            [],
            null,
            driver,
            new TemplateCatalogOptions
            {
                TemplatesUrl = "http://127.0.0.1:1/templates.yaml",
                MetadataUrl = "http://127.0.0.1:1/templates.metadata.yaml",
                CacheDirectory = cacheDirectory,
                RequestTimeout = TimeSpan.FromSeconds(2),
                EnableBackgroundRefresh = false,
            },
            configStore);

        try
        {
            await app.StartAsync();

            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            await InitializeMcpAsync(client);

            using var previewResponse = await client.PostAsync(
                "/mcp",
                CreateMcpToolCallRequest("preview_template_install", new { templateId = "postgres" }));
            var previewText = ExtractMcpText(await previewResponse.Content.ReadAsStringAsync());
            using var previewEnvelope = JsonDocument.Parse(previewText);
            using var previewDocument = JsonDocument.Parse(
                previewEnvelope.RootElement.GetProperty("result").GetString()!);
            var previewId = previewDocument.RootElement.GetProperty("previewId").GetString()!;

            using var installResponse = await client.PostAsync(
                "/mcp",
                CreateMcpToolCallRequest("install_template", new { previewId }));
            var installText = ExtractMcpText(await installResponse.Content.ReadAsStringAsync());

            using var installEnvelope = JsonDocument.Parse(installText);
            installEnvelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(installText);
            installEnvelope.RootElement.GetProperty("failure").GetProperty("reason").GetString()
                .Should().Be("elicitation_unsupported");

            driver.PullImageCalls.Should().Be(0);
            driver.CreateVolumeCalls.Should().Be(0);
            driver.RunContainerCalls.Should().Be(0);
            configStore.Load("postgres").Should().BeNull();
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}

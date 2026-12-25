using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using WinContainers.Core;
using WinContainers.Core.Compose;
using ModelContextProtocol.Protocol;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;
using WinContainers.Service.Host;
using WinContainers.Service.Mcp;

namespace WinContainers.Tests.Integration;

[Collection(ServiceHostCollection.Name)]
public sealed class ComposeRestTests : ServiceHostTestBase
{
    private const string SecretValue = "compose-http-secret-do-not-leak";
    private const string MinimalYaml = """
        name: demo
        services:
          web:
            image: nginx:alpine
            container_name: demo-web
            ports:
              - "8080:80"
            volumes:
              - data:/usr/share/nginx/html
            environment:
              GREETING: hello
              API_TOKEN: compose-http-secret-do-not-leak
        """;

    [Fact]
    public async Task ComposeEndpoints_ShouldImportReviewUpStatusListAndDown()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-rest-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));

        await WithHostAsync(driver, store, clock, async client =>
        {
            using var importResponse = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            importResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var importBody = await importResponse.Content.ReadAsStringAsync();
            importBody.Should().NotContain(SecretValue);
            importBody.Should().NotContain("hello");
            importBody.Should().NotContain("/usr/share/nginx/html");
            importBody.Should().Contain("API_TOKEN");
            using var importDoc = JsonDocument.Parse(importBody);
            importDoc.RootElement.GetProperty("project").GetProperty("projectName").GetString().Should().Be("demo");
            var reviewToken = importDoc.RootElement.GetProperty("review").GetProperty("reviewToken").GetString();
            reviewToken.Should().NotBeNullOrWhiteSpace();

            using var listResponse = await client.GetAsync("/api/compose/projects");
            listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var listBody = await listResponse.Content.ReadAsStringAsync();
            listBody.Should().NotContain(SecretValue);
            listBody.Should().NotContain("/usr/share/nginx/html");
            listBody.Should().NotContain("demo_data");
            using var listDoc = JsonDocument.Parse(listBody);
            listDoc.RootElement.GetProperty("projects").GetArrayLength().Should().Be(1);
            listDoc.RootElement.GetProperty("projects")[0].GetProperty("projectName").GetString().Should().Be("demo");

            using var upResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/up",
                new { reviewToken });
            upResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var upBody = await upResponse.Content.ReadAsStringAsync();
            upBody.Should().NotContain(SecretValue);
            upBody.Should().NotContain("hello");
            upBody.Should().NotContain("/usr/share/nginx/html");
            using var upDoc = JsonDocument.Parse(upBody);
            upDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(upBody);

            var network = driver.NetworkCreates.Should().ContainSingle().Subject;
            network.Name.Should().Be("demo_default");
            network.Labels[ComposeLabels.Project].Should().Be("demo");
            var volume = driver.VolumeCreates.Should().ContainSingle().Subject;
            volume.Name.Should().Be("demo_data");
            volume.Labels[ComposeLabels.Project].Should().Be("demo");
            var run = driver.RunSpecs.Should().ContainSingle().Subject;
            run.Image.Should().Be("nginx:alpine");
            run.Name.Should().Be("demo-web");
            run.Network.Should().Be("demo_default");
            run.Labels[ComposeLabels.Project].Should().Be("demo");
            run.Labels[ComposeLabels.Service].Should().Be("web");
            run.Labels[ComposeLabels.ConfigHash].Should().Be(importDoc.RootElement.GetProperty("review").GetProperty("configHash").GetString());
            run.Labels[ComposeLabels.Managed].Should().Be("true");

            using var statusResponse = await client.GetAsync("/api/compose/projects/demo");
            statusResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var statusBody = await statusResponse.Content.ReadAsStringAsync();
            statusBody.Should().NotContain(SecretValue);
            statusBody.Should().NotContain("hello");
            statusBody.Should().NotContain("/usr/share/nginx/html");
            statusBody.Should().NotContain("demo_data");
            using var statusDoc = JsonDocument.Parse(statusBody);
            statusDoc.RootElement.GetProperty("projectName").GetString().Should().Be("demo");
            statusDoc.RootElement.GetProperty("services")[0].GetProperty("service").GetString().Should().Be("web");
            statusDoc.RootElement.GetProperty("services")[0].GetProperty("state").GetString().Should().Be("running");

            using var reviewResponse = await client.PostAsync("/api/compose/projects/demo/review?operation=Down", null);
            reviewResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var reviewBody = await reviewResponse.Content.ReadAsStringAsync();
            reviewBody.Should().NotContain(SecretValue);
            using var reviewDoc = JsonDocument.Parse(reviewBody);
            var downToken = reviewDoc.RootElement.GetProperty("reviewToken").GetString();

            using var downResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/down",
                new { reviewToken = downToken });
            downResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var downBody = await downResponse.Content.ReadAsStringAsync();
            downBody.Should().NotContain(SecretValue);
            downBody.Should().NotContain("/usr/share/nginx/html");
            using var downDoc = JsonDocument.Parse(downBody);
            downDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(downBody);

            const string editedYaml = """
                name: demo
                services:
                  web:
                    image: nginx:1.27
                """;
            using var updateResponse = await client.PutAsJsonAsync(
                "/api/compose/projects/demo",
                new { yaml = editedYaml });
            updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var updateBody = await updateResponse.Content.ReadAsStringAsync();
            updateBody.Should().NotContain(SecretValue);
            using var updateDoc = JsonDocument.Parse(updateBody);
            updateDoc.RootElement.GetProperty("project").GetProperty("projectName").GetString().Should().Be("demo");

            driver.RemovedContainers.Should().Contain("id-demo-web");
            driver.RemovedNetworks.Should().Equal("demo_default");
            driver.RemovedVolumes.Should().BeEmpty();
            driver.RemainingVolumes.Should().Contain("demo_data");
        });

        if (Directory.Exists(tempDirectory))
            Directory.Delete(tempDirectory, recursive: true);
    }

    [Fact]
    public async Task ComposeLifecycleEndpoints_ShouldPlanRestartAndStopAppliedSnapshot()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-rest-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));

        await WithHostAsync(driver, store, clock, async client =>
        {
            using var importResponse = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            importResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var importDoc = JsonDocument.Parse(await importResponse.Content.ReadAsStringAsync());
            var upToken = importDoc.RootElement.GetProperty("review").GetProperty("reviewToken").GetString();

            using var upResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/up",
                new { reviewToken = upToken });
            upResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using var planResponse = await client.GetAsync("/api/compose/projects/demo/plan?operation=Up");
            planResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var planDoc = JsonDocument.Parse(await planResponse.Content.ReadAsStringAsync());
            planDoc.RootElement.GetProperty("entries")[0].GetProperty("action").GetString().Should().Be("Keep");

            using var invalidPlanResponse = await client.GetAsync("/api/compose/projects/demo/plan?operation=Explode");
            invalidPlanResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);

            using var restartReviewResponse = await client.PostAsync("/api/compose/projects/demo/review?operation=Restart", null);
            using var restartReviewDoc = JsonDocument.Parse(await restartReviewResponse.Content.ReadAsStringAsync());
            var restartToken = restartReviewDoc.RootElement.GetProperty("reviewToken").GetString();
            using var restartResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/restart",
                new { reviewToken = restartToken });
            restartResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var restartBody = await restartResponse.Content.ReadAsStringAsync();
            using var restartDoc = JsonDocument.Parse(restartBody);
            restartDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(restartBody);
            driver.RestartedContainers.Should().Contain("id-demo-web");

            using var stopReviewResponse = await client.PostAsync("/api/compose/projects/demo/review?operation=Stop", null);
            using var stopReviewDoc = JsonDocument.Parse(await stopReviewResponse.Content.ReadAsStringAsync());
            var stopToken = stopReviewDoc.RootElement.GetProperty("reviewToken").GetString();
            using var stopResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/stop",
                new { reviewToken = stopToken });
            stopResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var stopBody = await stopResponse.Content.ReadAsStringAsync();
            using var stopDoc = JsonDocument.Parse(stopBody);
            stopDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(stopBody);
            driver.StoppedContainers.Should().Contain("id-demo-web");

            using var restartPlanResponse = await client.GetAsync("/api/compose/projects/demo/plan?operation=Restart");
            restartPlanResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var restartPlanDoc = JsonDocument.Parse(await restartPlanResponse.Content.ReadAsStringAsync());
            restartPlanDoc.RootElement.GetProperty("entries")[0].GetProperty("action").GetString().Should().Be("Restart");
        });

        if (Directory.Exists(tempDirectory))
            Directory.Delete(tempDirectory, recursive: true);
    }

    [Fact]
    public async Task McpComposeTools_ShouldRegisterReadOnlyToolsAndFailClosedBeforeMutation()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-mcp-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var originalPolicy = McpDestructiveConfirmationPolicy.Enabled;
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(false);

        var app = ServiceHost.Build([], null, driver, composeProjectStore: store, timeProvider: clock);
        try
        {
            await app.StartAsync();
            using var httpClient = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };
            httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            await InitializeMcpAsync(httpClient);

            using var toolsResponse = await httpClient.PostAsync("/mcp", CreateMcpToolsListRequest());
            var toolsBody = await toolsResponse.Content.ReadAsStringAsync();
            toolsBody.Should().Contain("list_stacks");
            toolsBody.Should().Contain("compose_ps");
            toolsBody.Should().Contain("compose_up");
            toolsBody.Should().Contain("compose_down");
            toolsBody.Should().Contain("compose_restart");

            using var importResponse = await httpClient.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            importResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using var listResponse = await httpClient.PostAsync(
                "/mcp",
                CreateMcpToolCallRequest("list_stacks", new { }));
            var listText = ExtractMcpText(await listResponse.Content.ReadAsStringAsync());
            listText.Should().Contain("demo");
            listText.Should().Contain("web");
            listText.Should().NotContain(SecretValue);
            listText.Should().NotContain("/usr/share/nginx/html");

            using var psResponse = await httpClient.PostAsync(
                "/mcp",
                CreateMcpToolCallRequest("compose_ps", new { projectName = "demo" }));
            var psText = ExtractMcpText(await psResponse.Content.ReadAsStringAsync());
            psText.Should().Contain("web");
            psText.Should().NotContain(SecretValue);

            using var upResponse = await httpClient.PostAsync(
                "/mcp",
                CreateMcpToolCallRequest("compose_up", new { projectName = "demo" }));
            var upText = ExtractMcpText(await upResponse.Content.ReadAsStringAsync());
            upText.Should().Contain("elicitation_unsupported");
            upText.Should().NotContain(SecretValue);
            driver.MutatingCalls.Should().BeEmpty();
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
            McpDestructiveConfirmationPolicy.SetEnabled(originalPolicy);
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task McpComposeMutation_ShouldUseApprovedReviewTokenForRestart()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-mcp-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var originalPolicy = McpDestructiveConfirmationPolicy.Enabled;
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);

        var app = ServiceHost.Build([], null, driver, composeProjectStore: store, timeProvider: clock);
        try
        {
            await app.StartAsync();
            var endpoint = CreateLoopbackUri(app.Urls.First()).ToString().TrimEnd('/');
            using var setupClient = new HttpClient { BaseAddress = new Uri(endpoint) };
            using var importResponse = await setupClient.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            importResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var importDoc = JsonDocument.Parse(await importResponse.Content.ReadAsStringAsync());
            var upToken = importDoc.RootElement.GetProperty("review").GetProperty("reviewToken").GetString();
            using var upResponse = await setupClient.PostAsJsonAsync(
                "/api/compose/projects/demo/up",
                new { reviewToken = upToken });
            upResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using var mcpHttpClient = new HttpClient();
            var transport = new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = new Uri($"{endpoint}/mcp") },
                mcpHttpClient,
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
                        ElicitationHandler = (request, _) =>
                        {
                            var message = request?.Message ?? string.Empty;
                            message.Should().NotContain(SecretValue);
                            message.Should().NotContain("hello");
                            message.Should().NotContain("/usr/share/nginx/html");
                            message.Should().Contain("compose_restart");
                            message.Should().Contain("rows");
                            message.Should().Contain("plan");
                            message.Should().Contain("Restart");
                            message.Should().Contain("8080:80");
                            return ValueTask.FromResult(new ElicitResult
                            {
                                Action = "accept",
                                Content = new Dictionary<string, JsonElement>
                                {
                                    ["Allow"] = JsonSerializer.SerializeToElement("allow")
                                }
                            });
                        }
                    }
                },
                NullLoggerFactory.Instance);

            var result = await client.CallToolAsync(
                "compose_restart",
                new Dictionary<string, object?> { ["projectName"] = "demo" });
            result.IsError.Should().NotBeTrue();
            driver.RestartedContainers.Should().ContainSingle().Which.Should().Be("id-demo-web");
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
            McpDestructiveConfirmationPolicy.SetEnabled(originalPolicy);
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task McpComposeMutation_ShouldNotApplyWhenHumanDeniesReview()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-mcp-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var originalPolicy = McpDestructiveConfirmationPolicy.Enabled;
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);

        var app = ServiceHost.Build([], null, driver, composeProjectStore: store, timeProvider: clock);
        try
        {
            await app.StartAsync();
            var endpoint = CreateLoopbackUri(app.Urls.First()).ToString().TrimEnd('/');
            using var setupClient = new HttpClient { BaseAddress = new Uri(endpoint) };
            using var importResponse = await setupClient.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            importResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using var mcpHttpClient = new HttpClient();
            var transport = new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = new Uri($"{endpoint}/mcp") },
                mcpHttpClient,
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
                            Action = "decline"
                        })
                    }
                },
                NullLoggerFactory.Instance);

            var result = await client.CallToolAsync(
                "compose_up",
                new Dictionary<string, object?> { ["projectName"] = "demo" });
            result.IsError.Should().NotBeTrue();
            driver.MutatingCalls.Should().BeEmpty();
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
            McpDestructiveConfirmationPolicy.SetEnabled(originalPolicy);
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ComposeUp_WithInvalidOrExpiredToken_ShouldReturnConflictAndTouchNothing()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-rest-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));

        await WithHostAsync(driver, store, clock, async client =>
        {
            using var importResponse = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            importResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using var invalidResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/up",
                new { reviewToken = "not-a-token" });
            invalidResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
            driver.MutatingCalls.Should().BeEmpty();

            using var reviewResponse = await client.PostAsync("/api/compose/projects/demo/review", null);
            using var reviewDoc = JsonDocument.Parse(await reviewResponse.Content.ReadAsStringAsync());
            var token = reviewDoc.RootElement.GetProperty("reviewToken").GetString();
            clock.Advance(TimeSpan.FromMinutes(10));

            using var expiredResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/up",
                new { reviewToken = token });
            expiredResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var expiredBody = await expiredResponse.Content.ReadAsStringAsync();
            expiredBody.Should().Contain("token_expired");
            driver.MutatingCalls.Should().BeEmpty();
        });

        if (Directory.Exists(tempDirectory))
            Directory.Delete(tempDirectory, recursive: true);
    }

    [Fact]
    public async Task ComposePut_WithConflictingYamlName_ShouldRejectBeforeSavingAndKeepRouteIdentity()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-rest-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));

        await WithHostAsync(driver, store, clock, async client =>
        {
            using var importResponse = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            importResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var originalHash = store.Get("demo")!.Desired.ConfigHash;

            const string conflictingYaml = """
                name: other
                services:
                  web:
                    image: nginx:1.28
                """;
            using var conflictResponse = await client.PutAsJsonAsync(
                "/api/compose/projects/demo",
                new { yaml = conflictingYaml });
            conflictResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            store.Get("other").Should().BeNull();
            var unchanged = store.Get("demo")!;
            unchanged.Desired.ProjectName.Should().Be("demo");
            unchanged.Desired.ConfigHash.Should().Be(originalHash);

            const string unnamedYaml = """
                services:
                  web:
                    image: nginx:1.29
                """;
            using var updateResponse = await client.PutAsJsonAsync(
                "/api/compose/projects/demo",
                new { yaml = unnamedYaml });
            updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var updateBody = await updateResponse.Content.ReadAsStringAsync();
            using var updateDoc = JsonDocument.Parse(updateBody);
            updateDoc.RootElement.GetProperty("project").GetProperty("projectName").GetString().Should().Be("demo");
            store.Get("demo")!.Desired.Services["web"].Image.Should().Be("nginx:1.29");
            store.Get("other").Should().BeNull();
        });

        if (Directory.Exists(tempDirectory))
            Directory.Delete(tempDirectory, recursive: true);
    }

    [Fact]
    public async Task ComposeImport_WithInvalidYaml_ShouldBeRejectedBeforeStoreOrRuntimeMutation()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-rest-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));

        await WithHostAsync(driver, store, clock, async client =>
        {
            using var response = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = "services:\n  web:\n    image: [unterminated" });

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var body = await response.Content.ReadAsStringAsync();
            body.Should().Contain("error");
            driver.AllCalls.Should().BeEmpty();
            store.List().Should().BeEmpty();

            using var listResponse = await client.GetAsync("/api/compose/projects");
            using var listDoc = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
            listDoc.RootElement.GetProperty("projects").GetArrayLength().Should().Be(0);
        });

        if (Directory.Exists(tempDirectory))
            Directory.Delete(tempDirectory, recursive: true);
    }

    [Fact]
    public async Task ComposeStopAndRemoveEndpoints_ShouldUseOwnershipLabelsWithoutTokenAndRedactValues()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-rest-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));

        await WithHostAsync(driver, store, clock, async client =>
        {
            using var importResponse = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            using var importDoc = JsonDocument.Parse(await importResponse.Content.ReadAsStringAsync());
            var upToken = importDoc.RootElement.GetProperty("review").GetProperty("reviewToken").GetString();
            using var upResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/up",
                new { reviewToken = upToken });
            upResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using var stopResponse = await client.PostAsync("/api/compose/projects/demo/stop", null);
            stopResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var stopBody = await stopResponse.Content.ReadAsStringAsync();
            stopBody.Should().NotContain(SecretValue);
            stopBody.Should().NotContain("hello");
            using var stopDoc = JsonDocument.Parse(stopBody);
            stopDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(stopBody);
            driver.StoppedContainers.Should().Contain("id-demo-web");

            using var removeResponse = await client.PostAsync("/api/compose/projects/demo/remove", null);
            removeResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var removeBody = await removeResponse.Content.ReadAsStringAsync();
            removeBody.Should().NotContain(SecretValue);
            removeBody.Should().NotContain("/usr/share/nginx/html");
            using var removeDoc = JsonDocument.Parse(removeBody);
            removeDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(removeBody);
            removeDoc.RootElement.GetProperty("operation").GetString().Should().Be("Remove");
            driver.RemovedContainers.Should().Contain("id-demo-web");
            driver.RemovedNetworks.Should().Equal("demo_default");
            driver.RemovedVolumes.Should().Equal("demo_data");

            using var statusResponse = await client.GetAsync("/api/compose/projects/demo");
            statusResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

            using var reimportResponse = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            reimportResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var deleteResponse = await client.DeleteAsync("/api/compose/projects/demo");
            deleteResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var deleteDoc = JsonDocument.Parse(await deleteResponse.Content.ReadAsStringAsync());
            deleteDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            deleteDoc.RootElement.GetProperty("operation").GetString().Should().Be("Remove");
            using var afterDeleteResponse = await client.GetAsync("/api/compose/projects/demo");
            afterDeleteResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        });

        if (Directory.Exists(tempDirectory))
            Directory.Delete(tempDirectory, recursive: true);
    }

    [Fact]
    public async Task ComposeDownAndRemove_WhenConfigurationIsBlocked_ShouldStillSucceedWithoutReviewToken()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-rest-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));

        await WithHostAsync(driver, store, clock, async client =>
        {
            using var importResponse = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml });
            using var importDoc = JsonDocument.Parse(await importResponse.Content.ReadAsStringAsync());
            var upToken = importDoc.RootElement.GetProperty("review").GetProperty("reviewToken").GetString();
            using var upResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/up",
                new { reviewToken = upToken });
            upResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using var blockedImport = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new { yaml = MinimalYaml + "\n    privileged: true" });
            blockedImport.StatusCode.Should().Be(HttpStatusCode.OK);
            var blockedBody = await blockedImport.Content.ReadAsStringAsync();
            blockedBody.Should().Contain("Blocked");

            using var downResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/demo/down",
                new { });
            downResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var downDoc = JsonDocument.Parse(await downResponse.Content.ReadAsStringAsync());
            downDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
            driver.RemovedContainers.Should().Contain("id-demo-web");
            driver.RemovedNetworks.Should().Equal("demo_default");
            driver.RemovedVolumes.Should().BeEmpty();
            driver.RemainingVolumes.Should().Contain("demo_data");

            using var removeResponse = await client.PostAsync("/api/compose/projects/demo/remove", null);
            removeResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            driver.RemovedVolumes.Should().Equal("demo_data");
            using var statusResponse = await client.GetAsync("/api/compose/projects/demo");
            statusResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        });

        if (Directory.Exists(tempDirectory))
            Directory.Delete(tempDirectory, recursive: true);
    }

    [Fact]
    public async Task ComposeReviewAndUp_ShouldSelectProfilesAndRejectMismatchedSelection()
    {
        const string yaml = """
            name: profilerest
            services:
              web:
                image: nginx:${WEB_TAG:?tag is required}
              debug:
                image: busybox
                profiles: [debug]
            """;
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-rest-tests", Guid.NewGuid().ToString("N"));
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(tempDirectory, new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));

        await WithHostAsync(driver, store, clock, async client =>
        {
            using var importResponse = await client.PostAsJsonAsync(
                "/api/compose/projects",
                new
                {
                    yaml,
                    environment = new Dictionary<string, string?> { ["WEB_TAG"] = "alpine" }
                });
            importResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var importDoc = JsonDocument.Parse(await importResponse.Content.ReadAsStringAsync());
            var defaultToken = importDoc.RootElement.GetProperty("review").GetProperty("reviewToken").GetString();
            var serviceNames = importDoc.RootElement.GetProperty("review").GetProperty("services")
                .EnumerateArray()
                .Select(service => service.GetProperty("service").GetString())
                .ToList();
            serviceNames.Should().Equal("web");
            importDoc.RootElement.GetProperty("review").GetProperty("services")[0]
                .GetProperty("image").GetString().Should().Be("nginx:alpine");

            using var reviewResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/profilerest/review",
                new { profiles = new[] { "debug" } });
            reviewResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var reviewDoc = JsonDocument.Parse(await reviewResponse.Content.ReadAsStringAsync());
            var debugToken = reviewDoc.RootElement.GetProperty("reviewToken").GetString();
            var debugServices = reviewDoc.RootElement.GetProperty("services")
                .EnumerateArray()
                .Select(service => service.GetProperty("service").GetString())
                .ToList();
            debugServices.Should().Equal("debug", "web");
            reviewDoc.RootElement.GetProperty("profiles")
                .EnumerateArray()
                .Select(profile => profile.GetString())
                .Should().Equal("debug");

            using var mismatchResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/profilerest/up",
                new { reviewToken = defaultToken, profiles = new[] { "debug" } });
            mismatchResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var mismatchBody = await mismatchResponse.Content.ReadAsStringAsync();
            mismatchBody.Should().Contain("config_drift");
            driver.MutatingCalls.Should().BeEmpty();

            using var upResponse = await client.PostAsJsonAsync(
                "/api/compose/projects/profilerest/up",
                new { reviewToken = debugToken, profiles = new[] { "debug" } });
            upResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var upBody = await upResponse.Content.ReadAsStringAsync();
            using var upDoc = JsonDocument.Parse(upBody);
            upDoc.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(upBody);
            driver.RunSpecs.Select(spec => spec.Name).Should().BeEquivalentTo("profilerest_web", "profilerest_debug");
        });

        if (Directory.Exists(tempDirectory))
            Directory.Delete(tempDirectory, recursive: true);
    }

    [Fact]
    public async Task ComposeImport_FromSourcePathWithSiblingOverrideAndDotEnv_ShouldResolveFileGraph()
    {
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-rest-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        File.WriteAllText(Path.Combine(tempDirectory, ".env"), "APP_TAG=1.27\nAPP_SECRET=compose-http-secret-do-not-leak\n");
        var basePath = Path.Combine(tempDirectory, "docker-compose.yml");
        File.WriteAllText(basePath, """
            name: filerest
            services:
              web:
                image: nginx:${APP_TAG}
                environment:
                  API_TOKEN: ${APP_SECRET}
            """);
        File.WriteAllText(Path.Combine(tempDirectory, "docker-compose.override.yml"), """
            services:
              web:
                environment:
                  OVERRIDE: applied
            """);
        var driver = new ComposeRestDriver();
        var store = new ComposeProjectStore(Path.Combine(tempDirectory, "store"), new Base64Protector());
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));

        try
        {
            await WithHostAsync(driver, store, clock, async client =>
            {
                using var importResponse = await client.PostAsJsonAsync(
                    "/api/compose/projects",
                    new { sourcePath = basePath });
                importResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                var body = await importResponse.Content.ReadAsStringAsync();
                body.Should().NotContain(SecretValue);
                body.Should().NotContain("applied");
                using var doc = JsonDocument.Parse(body);
                doc.RootElement.GetProperty("project").GetProperty("projectName").GetString().Should().Be("filerest");
                doc.RootElement.GetProperty("project").GetProperty("sourcePath").GetString().Should().Be(basePath);
                doc.RootElement.GetProperty("review").GetProperty("services")[0]
                    .GetProperty("image").GetString().Should().Be("nginx:1.27");

                var stored = store.Get("filerest")!;
                stored.Desired.Services["web"].Image.Should().Be("nginx:1.27");
                stored.Desired.Services["web"].Environment["API_TOKEN"].Should().Be(SecretValue);
                stored.Desired.Services["web"].Environment["OVERRIDE"].Should().Be("applied");
                driver.MutatingCalls.Should().BeEmpty();
            });
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ComposeTopLevelSecretsAndConfigs_ShouldStageReadOnlyAndRedactRestAndMcpSurfaces()
    {
        const string fileSecretSentinel = "http-file-secret-sentinel-237";
        const string envSecretSentinel = "http-env-secret-sentinel-237";
        const string inlineConfigSentinel = "http-inline-config-sentinel-237";
        const string fileConfigSentinel = "http-file-config-sentinel-237";
        const string secretTargetSentinel = "/run/secrets/http-target-sentinel-237";
        const string configTargetSentinel = "/etc/http-target-sentinel-237";
        var tempDirectory = Path.Combine(AppContext.BaseDirectory, "compose-secret-rest-tests", Guid.NewGuid().ToString("N"));
        var projectDirectory = Path.Combine(tempDirectory, "source");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, "db-password.txt"), fileSecretSentinel);
        File.WriteAllText(Path.Combine(projectDirectory, "app-file.conf"), fileConfigSentinel);
        var store = new ComposeProjectStore(Path.Combine(tempDirectory, "store"), new Base64Protector());
        var driver = new ComposeRestDriver();
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
        var yaml = $$"""
            name: secretrest
            secrets:
              db_password:
                file: ./db-password.txt
            configs:
              inline_cfg:
                content: {{inlineConfigSentinel}}
              file_cfg:
                file: ./app-file.conf
            services:
              web:
                image: nginx:alpine
                environment:
                  API_TOKEN: {{envSecretSentinel}}
                secrets:
                  - source: db_password
                    target: {{secretTargetSentinel}}
                configs:
                  - source: inline_cfg
                    target: {{configTargetSentinel}}
                  - source: file_cfg
                    target: /etc/app-file.conf
            """;
        var sentinels = new[]
        {
            fileSecretSentinel,
            envSecretSentinel,
            inlineConfigSentinel,
            fileConfigSentinel,
            secretTargetSentinel,
            configTargetSentinel
        };

        try
        {
            await WithHostAsync(driver, store, clock, async client =>
            {
                using var importResponse = await client.PostAsJsonAsync(
                    "/api/compose/projects",
                    new
                    {
                        yaml,
                        sourcePath = Path.Combine(projectDirectory, "docker-compose.yml")
                    });
                importResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                var importBody = await importResponse.Content.ReadAsStringAsync();
                foreach (var sentinel in sentinels)
                    importBody.Should().NotContain(sentinel);
                using var importDoc = JsonDocument.Parse(importBody);
                var upToken = importDoc.RootElement.GetProperty("review").GetProperty("reviewToken").GetString();

                using var upResponse = await client.PostAsJsonAsync(
                    "/api/compose/projects/secretrest/up",
                    new { reviewToken = upToken });
                upResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                var upBody = await upResponse.Content.ReadAsStringAsync();
                foreach (var sentinel in sentinels)
                    upBody.Should().NotContain(sentinel);

                var run = driver.RunSpecs.Should().ContainSingle().Subject;
                var secretMount = run.Volumes.Single(volume => volume.EndsWith($"{secretTargetSentinel}:ro", StringComparison.Ordinal));
                var inlineMount = run.Volumes.Single(volume => volume.EndsWith($"{configTargetSentinel}:ro", StringComparison.Ordinal));
                var fileConfigMount = run.Volumes.Single(volume => volume.EndsWith("/etc/app-file.conf:ro", StringComparison.Ordinal));
                var secretSource = StagedSource(secretMount, secretTargetSentinel);
                var inlineSource = StagedSource(inlineMount, configTargetSentinel);
                var fileConfigSource = StagedSource(fileConfigMount, "/etc/app-file.conf");
                File.ReadAllText(secretSource).Should().Be(fileSecretSentinel);
                File.ReadAllText(inlineSource).Should().Be(inlineConfigSentinel);
                File.ReadAllText(fileConfigSource).Should().Be(fileConfigSentinel);
                (File.GetAttributes(secretSource) & FileAttributes.ReadOnly).Should().NotBe(0);

                foreach (var path in new[]
                         {
                             "/api/compose/projects",
                             "/api/compose/projects/secretrest",
                             "/api/compose/projects/secretrest/status"
                         })
                {
                    using var response = await client.GetAsync(path);
                    response.StatusCode.Should().Be(HttpStatusCode.OK);
                    var body = await response.Content.ReadAsStringAsync();
                    foreach (var sentinel in sentinels)
                        body.Should().NotContain(sentinel);
                }

                var storedText = File.ReadAllText(store.GetFilePath());
                foreach (var sentinel in sentinels)
                    storedText.Should().NotContain(sentinel);

                var endpoint = client.BaseAddress!.ToString().TrimEnd('/');
                using var mcpHttpClient = new HttpClient();
                var transport = new HttpClientTransport(
                    new HttpClientTransportOptions { Endpoint = new Uri($"{endpoint}/mcp") },
                    mcpHttpClient,
                    NullLoggerFactory.Instance,
                    ownsHttpClient: false);
                await using var mcpClient = await McpClient.CreateAsync(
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
                            ElicitationHandler = (request, _) =>
                            {
                                var message = request?.Message ?? string.Empty;
                                foreach (var sentinel in sentinels)
                                    message.Should().NotContain(sentinel);
                                return ValueTask.FromResult(new ElicitResult
                                {
                                    Action = "accept",
                                    Content = new Dictionary<string, JsonElement>
                                    {
                                        ["Allow"] = JsonSerializer.SerializeToElement("allow")
                                    }
                                });
                            }
                        }
                    },
                    NullLoggerFactory.Instance);

                var listCall = await mcpClient.CallToolAsync(
                    "list_stacks",
                    new Dictionary<string, object?>());
                var listText = listCall.Content.OfType<TextContentBlock>().Single().Text;
                foreach (var sentinel in sentinels)
                    listText.Should().NotContain(sentinel);

                var psCall = await mcpClient.CallToolAsync(
                    "compose_ps",
                    new Dictionary<string, object?> { ["projectName"] = "secretrest" });
                var psText = psCall.Content.OfType<TextContentBlock>().Single().Text;
                foreach (var sentinel in sentinels)
                    psText.Should().NotContain(sentinel);

                var restartCall = await mcpClient.CallToolAsync(
                    "compose_restart",
                    new Dictionary<string, object?> { ["projectName"] = "secretrest" });
                restartCall.IsError.Should().NotBeTrue();
                var restartText = restartCall.Content.OfType<TextContentBlock>().Single().Text;
                foreach (var sentinel in sentinels)
                    restartText.Should().NotContain(sentinel);
                driver.RestartedContainers.Should().Contain("id-secretrest_web");

                using var reviewResponse = await client.PostAsJsonAsync(
                    "/api/compose/projects/secretrest/review",
                    new { operation = "Down" });
                reviewResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                var reviewBody = await reviewResponse.Content.ReadAsStringAsync();
                foreach (var sentinel in sentinels)
                    reviewBody.Should().NotContain(sentinel);
                using var reviewDoc = JsonDocument.Parse(reviewBody);
                var downToken = reviewDoc.RootElement.GetProperty("reviewToken").GetString();

                using var downResponse = await client.PostAsJsonAsync(
                    "/api/compose/projects/secretrest/down",
                    new { reviewToken = downToken });
                var downBody = await downResponse.Content.ReadAsStringAsync();
                downResponse.StatusCode.Should().Be(HttpStatusCode.OK, downBody);
                foreach (var sentinel in sentinels)
                    downBody.Should().NotContain(sentinel);
                Directory.Exists(Path.Combine(store.StorageDirectory, "compose-staging", "secretrest")).Should().BeFalse();
            });
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(tempDirectory, "*", SearchOption.AllDirectories))
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(tempDirectory, recursive: true);
            }
        }

        static string StagedSource(string volume, string target)
        {
            var suffix = $":{target}:ro";
            volume.Should().EndWith(suffix);
            return volume[..^suffix.Length];
        }
    }

    private static async Task WithHostAsync(
        ComposeRestDriver driver,
        ComposeProjectStore store,
        TimeProvider clock,
        Func<HttpClient, Task> test)
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var app = ServiceHost.Build(
            [],
            null,
            driver,
            composeProjectStore: store,
            timeProvider: clock);
        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };
            await test(client);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    private sealed class Base64Protector : IContainerConfigProtector
    {
        public string ProtectionScheme => "test-base64";
        public string Protect(string plaintext) => "protected:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedValue) =>
            Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue["protected:".Length..]));
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed record ResourceCreateCall(string Name, IReadOnlyDictionary<string, string> Labels);

    private sealed class FakeContainer
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public string Status { get; set; } = "Up 1 minute";
        public IReadOnlyDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();
    }

    private sealed class ComposeRestDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        private readonly List<FakeContainer> _containers = [];
        private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _networks = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _volumes = new(StringComparer.Ordinal);

        public List<string> AllCalls { get; } = [];
        public List<string> MutatingCalls { get; } = [];
        public List<ResourceCreateCall> NetworkCreates { get; } = [];
        public List<ResourceCreateCall> VolumeCreates { get; } = [];
        public List<ContainerRunSpec> RunSpecs { get; } = [];
        public List<string> RemovedContainers { get; } = [];
        public List<string> RestartedContainers { get; } = [];
        public List<string> RemovedNetworks { get; } = [];
        public List<string> RemovedVolumes { get; } = [];
        public List<string> StoppedContainers { get; } = [];
        public IReadOnlyCollection<string> RemainingVolumes => _volumes.Keys;

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("wslc 3.0.5.0");
        public Task<WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(WslcCapabilities.AllSupported());

        public Task<string> GetContainersAsync(CancellationToken ct)
        {
            AllCalls.Add("ps");
            var json = JsonSerializer.Serialize(_containers.Select(container => new
            {
                ID = container.Id,
                Names = container.Name,
                Status = container.Status,
                Labels = string.Join(",", container.Labels.Select(pair => $"{pair.Key}={pair.Value}"))
            }));
            return Task.FromResult(json);
        }

        public Task<string> StartContainerAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> StopContainerAsync(string id, CancellationToken ct)
        {
            MutatingCalls.Add($"stop {id}");
            StoppedContainers.Add(id);
            var container = _containers.FirstOrDefault(item => item.Id == id || item.Name == id);
            if (container is not null)
                container.Status = "Exited (0) 1 second ago";
            return Task.FromResult("ok");
        }
        public Task<string> RestartContainerAsync(string id, CancellationToken ct)
        {
            MutatingCalls.Add($"restart {id}");
            RestartedContainers.Add(id);
            return Task.FromResult("ok");
        }
        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult("ok");

        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default)
        {
            MutatingCalls.Add($"rm {id}");
            RemovedContainers.Add(id);
            _containers.RemoveAll(container => container.Id == id || container.Name == id);
            return Task.FromResult("ok");
        }

        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult("");
        public Task<string> GetImagesAsync(CancellationToken ct) { AllCalls.Add("images"); return Task.FromResult("[]"); }
        public Task<string> PullImageAsync(string image, CancellationToken ct) { MutatingCalls.Add($"pull {image}"); return Task.FromResult("ok"); }
        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) =>
            Task.FromResult(new ImageIdentityEvidence(image, ImageId: $"sha256:{image}"));

        public Task<string> GetVolumesAsync(CancellationToken ct)
        {
            AllCalls.Add("volumes");
            return Task.FromResult(JsonSerializer.Serialize(_volumes.Select(pair => new
            {
                Name = pair.Key,
                Labels = string.Join(",", pair.Value.Select(label => $"{label.Key}={label.Value}"))
            })));
        }

        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) =>
            CreateVolumeAsync(name, new Dictionary<string, string>(), ct);

        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct)
        {
            MutatingCalls.Add($"volume {name}");
            VolumeCreates.Add(new ResourceCreateCall(name, labels));
            _volumes[name] = labels;
            return Task.FromResult($"created {name}");
        }

        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct)
        {
            MutatingCalls.Add($"rm-volume {name}");
            RemovedVolumes.Add(name);
            _volumes.Remove(name);
            return Task.FromResult("ok");
        }

        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");

        public Task<string> GetNetworksAsync(CancellationToken ct)
        {
            AllCalls.Add("networks");
            return Task.FromResult(JsonSerializer.Serialize(_networks.Select(pair => new
            {
                Name = pair.Key,
                Labels = string.Join(",", pair.Value.Select(label => $"{label.Key}={label.Value}"))
            })));
        }

        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult("[]");

        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) =>
            CreateNetworkAsync(name, new Dictionary<string, string>(), ct);

        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct)
        {
            MutatingCalls.Add($"network {name}");
            NetworkCreates.Add(new ResourceCreateCall(name, labels));
            _networks[name] = labels;
            return Task.FromResult($"created {name}");
        }

        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct)
        {
            MutatingCalls.Add($"rm-network {name}");
            RemovedNetworks.Add(name);
            _networks.Remove(name);
            return Task.FromResult("ok");
        }

        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);


        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, CancellationToken ct = default, string? network = null, string? entrypoint = null, string? command = null) =>
            RunContainerAsync(new ContainerRunSpec
            {
                Image = image,
                Name = name,
                Ports = ports?.ToList() ?? [],
                Volumes = volumes?.ToList() ?? [],
                Environment = env?.ToList() ?? [],
                Network = network,
                Entrypoint = entrypoint,
                Command = command
            }, ct);

        public Task<string> RunContainerAsync(ContainerRunSpec spec, CancellationToken ct)
        {
            MutatingCalls.Add($"run {spec.Image}");
            RunSpecs.Add(spec);
            var id = $"id-{spec.Name ?? spec.Image}".Replace(':', '-');
            _containers.Add(new FakeContainer
            {
                Id = id,
                Name = spec.Name ?? id,
                Labels = spec.Labels
            });
            return Task.FromResult(id);
        }

        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => Task.FromResult("ok");
        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => Task.FromResult("ok");
    }
}


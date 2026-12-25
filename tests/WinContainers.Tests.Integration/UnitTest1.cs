using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using WinContainers.Core;
using WinContainers.Core.Templates;
using WinContainers.Runtime;
using WinContainers.Service.Host;
using WinContainers.Service.Mcp;
using WinContainers.Service.Templates;

namespace WinContainers.Tests.Integration;

[Collection(ServiceHostCollection.Name)]
public class UnitTest1 : ServiceHostTestBase
{
    private const string ExpectedPostgresDigest =
        "sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    [Fact]
    public async Task ServiceHost_ShouldFailClosedWhenMcpClientDoesNotSupportElicitation()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var driver = new IntegrationRecordingDriver();
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);
        var app = ServiceHost.Build(Array.Empty<string>(), null, driver);

        try
        {
            await app.StartAsync();

            var localAddress = CreateLoopbackUri(app.Urls.First());
            using var client = new HttpClient { BaseAddress = localAddress };
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            await InitializeMcpAsync(client);

            using var response = await client.PostAsync(
                "/mcp",
                CreateMcpToolCallRequest("remove_container", new { id = "integration-web" }));
            var text = ExtractMcpText(await response.Content.ReadAsStringAsync());

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            text.Should().Contain("elicitation");
            driver.RemoveContainerCalls.Should().Be(0);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldAllowMcpElicitationAndInvokeDestructiveDriverOnce()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var driver = new IntegrationRecordingDriver();
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);
        var app = ServiceHost.Build(Array.Empty<string>(), null, driver);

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
                                ["Allow"] = JsonSerializer.SerializeToElement("allow")
                            }
                        })
                    }
                },
                NullLoggerFactory.Instance);

            var result = await client.CallToolAsync(
                "remove_container",
                new Dictionary<string, object?> { ["id"] = "integration-web" });

            result.IsError.Should().NotBeTrue();
            driver.RemoveContainerCalls.Should().Be(1);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Theory]
    [InlineData("decline")]
    [InlineData("cancel")]
    [InlineData("wrong-allow")]
    [InlineData("non-string-allow")]
    [InlineData("missing-content")]
    [InlineData("handler-failure")]
    public async Task ServiceHost_ShouldBlockEveryNonAllowMcpElicitationOutcome(string outcome)
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var driver = new IntegrationRecordingDriver();
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);
        var app = ServiceHost.Build(Array.Empty<string>(), null, driver);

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
                        ElicitationHandler = (_, _) =>
                        {
                            if (outcome == "handler-failure")
                                throw new InvalidOperationException("test elicitation failure");

                            return ValueTask.FromResult(new ElicitResult
                            {
                                Action = outcome == "cancel" ? "cancel" : outcome == "decline" ? "decline" : "accept",
                                Content = outcome == "missing-content"
                                    ? null
                                    : new Dictionary<string, JsonElement>
                                    {
                                        ["Allow"] = outcome == "non-string-allow"
                                            ? JsonSerializer.SerializeToElement(1)
                                            : JsonSerializer.SerializeToElement(
                                                outcome == "wrong-allow" ? "deny" : "allow")
                                    }
                            });
                        }
                    }
                },
                NullLoggerFactory.Instance);

            var result = await client.CallToolAsync(
                "remove_container",
                new Dictionary<string, object?> { ["id"] = "integration-web" });

            result.IsError.Should().NotBeTrue();
            driver.RemoveContainerCalls.Should().Be(0);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldKeepRedeployApprovalPromptFreeOfSensitiveArguments()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var driver = new IntegrationRecordingDriver();
        string? elicitationMessage = null;
        const string tarDataSentinel = "dGFyLXNlY3JldC1wYXlsb2Fk";
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);
        var app = ServiceHost.Build(Array.Empty<string>(), null, driver);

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
                        ElicitationHandler = (request, _) =>
                        {
                            elicitationMessage = request?.Message ?? string.Empty;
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
                "redeploy_web_only",
                new Dictionary<string, object?>
                {
                    ["webContainerId"] = "web",
                    ["image"] = "replacement:image",
                    ["name"] = "replacement",
                    ["ports"] = "80:80",
                    ["volumes"] = "/secret/host:/secret/container",
                    ["env"] = $"SECRET_TOKEN=do-not-expose,TAR_DATA={tarDataSentinel}",
                    ["network"] = "app-network"
                });

            result.IsError.Should().NotBeTrue();
            elicitationMessage.Should().NotBeNull();
            elicitationMessage.Should().NotContain("do-not-expose");
            elicitationMessage.Should().NotContain(tarDataSentinel);
            elicitationMessage.Should().NotContain("/secret/host:/secret/container");
            driver.RemoveContainerCalls.Should().Be(1);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldExposeRuntimeInfoForAuthorizedRequests()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        var app = ServiceHost.Build(Array.Empty<string>());

        try
        {
            await app.StartAsync();

            var address = app.Urls.First();
            var localAddress = CreateLoopbackUri(address);

            using var client = new HttpClient { BaseAddress = localAddress };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

            using var response = await client.GetAsync("/api/info");
            var json = await response.Content.ReadAsStringAsync();

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var document = JsonDocument.Parse(json);
            document.RootElement.GetProperty("port").GetString().Should().NotBeNullOrWhiteSpace();
            document.RootElement.GetProperty("token").GetString().Should().Be("configured");
            document.RootElement.GetProperty("scripts").ValueKind.Should().Be(JsonValueKind.Array);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldRejectUnauthorizedRequests()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        var app = ServiceHost.Build(Array.Empty<string>());

        try
        {
            await app.StartAsync();

            var address = app.Urls.First();
            var localAddress = CreateLoopbackUri(address);

            using var client = new HttpClient { BaseAddress = localAddress };

            using var response = await client.GetAsync("/api/info");

            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Theory]
    [InlineData("Host", "attacker.example")]
    [InlineData("Origin", "https://attacker.example")]
    [InlineData("Origin", "http://localhost:18080")]
    [InlineData("Origin", "null")]
    public async Task ServiceHost_ShouldRejectInvalidHostAndOriginHeaders(string headerName, string headerValue)
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        var app = ServiceHost.Build(Array.Empty<string>());

        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
            if (headerName == "Host")
            {
                request.Headers.Host = headerValue;
            }
            else
            {
                request.Headers.TryAddWithoutValidation(headerName, headerValue).Should().BeTrue();
            }

            using var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldAcceptExactSameOriginRequests()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        var app = ServiceHost.Build(Array.Empty<string>());

        try
        {
            await app.StartAsync();
            var baseAddress = CreateLoopbackUri(app.Urls.First());
            using var client = new HttpClient { BaseAddress = baseAddress };
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
            request.Headers.TryAddWithoutValidation("Origin", baseAddress.GetLeftPart(UriPartial.Authority)).Should().BeTrue();

            using var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldRejectUnauthorizedMcpRequests()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        var app = ServiceHost.Build(Array.Empty<string>());

        try
        {
            await app.StartAsync();

            var address = app.Urls.First();
            var localAddress = CreateLoopbackUri(address);

            using var client = new HttpClient { BaseAddress = localAddress };
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            using var response = await client.PostAsync("/mcp", CreateMcpToolsListRequest());

            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldExposeMcpToolsForAuthorizedRequests()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        var app = ServiceHost.Build(Array.Empty<string>());

        try
        {
            await app.StartAsync();

            var address = app.Urls.First();
            var localAddress = CreateLoopbackUri(address);

            using var client = new HttpClient { BaseAddress = localAddress };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            await InitializeMcpAsync(client);

            using var response = await client.PostAsync("/mcp", CreateMcpToolsListRequest());
            var body = await response.Content.ReadAsStringAsync();

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Content.Headers.ContentType?.MediaType.Should().Be("text/event-stream");

            var dataLine = body.Split('\n').First(line => line.StartsWith("data: ", StringComparison.Ordinal));
            using var document = JsonDocument.Parse(dataLine["data: ".Length..]);

            document.RootElement.GetProperty("jsonrpc").GetString().Should().Be("2.0");
            var toolNames = document.RootElement.GetProperty("result").GetProperty("tools")
                .EnumerateArray()
                .Select(tool => tool.GetProperty("name").GetString())
                .ToArray();

            toolNames.Should().Contain("health_check");
            toolNames.Should().Contain("load_image");
            toolNames.Should().Contain("start_image_upload");
            toolNames.Should().Contain("upload_image_chunk");
            toolNames.Should().Contain("finish_image_upload");
            toolNames.Should().Contain("install_template");
            toolNames.Should().Contain("get_template_provenance");

            var runContainer = document.RootElement.GetProperty("result").GetProperty("tools")
                .EnumerateArray()
                .Single(tool => tool.GetProperty("name").GetString() == "run_container");
            runContainer.GetProperty("inputSchema").GetProperty("properties")
                .TryGetProperty("network", out _).Should().BeTrue();
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldServePackagedSkillsOverMcp()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        var app = ServiceHost.Build(Array.Empty<string>());

        try
        {
            await app.StartAsync();

            var endpoint = new Uri($"{CreateLoopbackUri(app.Urls.First()).ToString().TrimEnd('/')}/mcp");
            using var httpClient = new HttpClient();
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
            var transport = new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = endpoint },
                httpClient,
                NullLoggerFactory.Instance,
                ownsHttpClient: false);
            await using var client = await McpClient.CreateAsync(
                transport,
                new McpClientOptions
                {
                    ProtocolVersion = "2025-11-25",
                    ClientInfo = new Implementation { Name = "WinContainers.Tests", Version = "1.0" }
                },
                NullLoggerFactory.Instance);

            client.ServerCapabilities.SupportsSkills().Should().BeTrue();
            client.ServerInstructions.Should().Contain(
                "skill://wincontainer/deploying-to-wincontainer/SKILL.md");
            client.ServerInstructions.Should().Contain(
                "before planning or changing Wincontainer state");

            var skills = await client.ListSkillsAsync();
            skills.Should().ContainSingle();
            var skill = skills.Single();
            skill.Uri.Should().Be("skill://wincontainer/deploying-to-wincontainer/SKILL.md");
            skill.Name.Should().Be("deploying-to-wincontainer");
            skill.Description.Should().Contain("deploying");
            skill.Resources.IsDynamic.Should().BeFalse();
            skill.Resources.Entries.Should().ContainSingle();

            var manifestResource = skill.Resources.Entries!.Single();
            manifestResource.Uri.Should().Be(skill.Uri);

            var skillPath = Path.Combine(
                AppContext.BaseDirectory,
                "Skills",
                "deploying-to-wincontainer",
                "SKILL.md");
            var skillBytes = await File.ReadAllBytesAsync(skillPath);
            manifestResource.Size.Should().Be(skillBytes.Length);
            manifestResource.Digest.Should().Be(
                $"sha256:{Convert.ToHexString(SHA256.HashData(skillBytes)).ToLowerInvariant()}");

            var directlyRetrieved = await client.GetSkillAsync(skill.Uri);
            directlyRetrieved.Uri.Should().Be(skill.Uri);

            var readResult = await client.ReadSkillResourceAsync(skill, skill.Uri);
            var textResource = Assert.IsType<TextResourceContents>(Assert.Single(readResult.Contents));
            textResource.Text.Should().Be(Encoding.UTF8.GetString(skillBytes));

            var tools = await client.ListToolsAsync();
            tools.Should().Contain(tool => tool.Name == "health_check");
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_ShouldReturn404ForMcpWhenDisabled()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var logger = new TestRequestLogger { McpEnabled = false };
        var app = ServiceHost.Build(Array.Empty<string>(), logger);

        try
        {
            await app.StartAsync();

            var address = app.Urls.First();
            var localAddress = CreateLoopbackUri(address);

            using var client = new HttpClient { BaseAddress = localAddress };

            using var response = await client.PostAsync("/mcp", CreateMcpToolsListRequest());

            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_Health_ShouldReportToggleState()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var logger = new TestRequestLogger
        {
            McpEnabled = false,
            AllowRemoteApiAccess = false,
            McpLoggingEnabled = true
        };
        var app = ServiceHost.Build(Array.Empty<string>(), logger);

        try
        {
            await app.StartAsync();

            var address = app.Urls.First();
            var localAddress = CreateLoopbackUri(address);

            using var client = new HttpClient { BaseAddress = localAddress };

            using var response = await client.GetAsync("/api/health");
            var json = await response.Content.ReadAsStringAsync();

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var document = JsonDocument.Parse(json);
            document.RootElement.GetProperty("mcpEnabled").GetBoolean().Should().BeFalse();
            document.RootElement.GetProperty("apiRemoteAccessEnabled").GetBoolean().Should().BeFalse();
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public void ServiceHost_ShouldRefusePlaintextRemoteHttp()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        var originalHost = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST");
        var originalCertificate = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_CERT_PATH");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", "0.0.0.0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_CERT_PATH", null);

        try
        {
            var exception = Assert.Throws<InvalidOperationException>(() => ServiceHost.Build(Array.Empty<string>()));
            exception.Message.Should().Contain("Plaintext remote HTTP is not supported");
            exception.Message.Should().Contain("WINCONTAINERS_SERVICE_CERT_PATH");
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", originalHost);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_CERT_PATH", originalCertificate);
        }
    }

    [Fact]
    public async Task ServiceHost_McpLogging_ShouldLogToolCallsWhenEnabled()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var logger = new TestRequestLogger { McpLoggingEnabled = true };
        var app = ServiceHost.Build(Array.Empty<string>(), logger);

        try
        {
            await app.StartAsync();

            var address = app.Urls.First();
            var localAddress = CreateLoopbackUri(address);

            using var client = new HttpClient { BaseAddress = localAddress };
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            await InitializeMcpAsync(client);

            using var response = await client.PostAsync("/mcp", CreateMcpToolsListRequest());

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            logger.McpLogs.Should().Contain(log => log.StartsWith("/mcp [tools/list]", StringComparison.Ordinal));
            logger.McpLogs.Should().Contain(log => log.EndsWith("|ok", StringComparison.Ordinal));
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task ServiceHost_McpLogging_ShouldSkipWhenDisabled()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var logger = new TestRequestLogger { McpLoggingEnabled = false };
        var app = ServiceHost.Build(Array.Empty<string>(), logger);

        try
        {
            await app.StartAsync();

            var address = app.Urls.First();
            var localAddress = CreateLoopbackUri(address);

            using var client = new HttpClient { BaseAddress = localAddress };
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            await InitializeMcpAsync(client);

            using var response = await client.PostAsync("/mcp", CreateMcpToolsListRequest());

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            logger.McpLogs.Should().BeEmpty();
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact(Skip = "WSLC is not available in CI by default")]
    public void WslcRuntime_ShouldBeReachable()
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("wslc", "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };

        process.Start().Should().BeTrue();
        process.WaitForExit();

        process.ExitCode.Should().Be(0);
    }
}

internal sealed record IntegrationRunContainerInvocation(
    string Image,
    string? Name,
    string[] Ports,
    string[] Volumes,
    string[] Env);

internal sealed class IntegrationRecordingDriver : IWslcDriver
{
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

    private readonly List<string> _createdContainers = [];

    private readonly List<string> _createdVolumes = [];

    public int RemoveContainerCalls { get; private set; }

    public int PullImageCalls { get; private set; }

    public int RunContainerCalls { get; private set; }

    public int CreateVolumeCalls { get; private set; }

    public string InspectContainerJson { get; set; } = "{}";

    public string ContainerLogsResult { get; set; } = string.Empty;

    public List<(string Id, int Tail)> ContainerLogsCalls { get; } = [];

    public string ExecShellResult { get; set; } = string.Empty;

    public List<(string Id, string Command, string? Shell)> ExecShellCalls { get; } = [];

    public List<IntegrationRunContainerInvocation> RunInvocations { get; } = [];

    public List<string> PulledImages { get; } = [];

    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
    public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("integration");
    public Task<WinContainers.Core.WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WinContainers.Core.WslcCapabilities.AllSupported());

    public Task<string> GetContainersAsync(CancellationToken ct)
        => Task.FromResult(_createdContainers.Count == 0
            ? "[]"
            : JsonSerializer.Serialize(_createdContainers.Select(entry => new
            {
                ID = entry,
                Names = entry,
                Status = "Up",
                Ports = "127.0.0.1:5544->5432/tcp",
            })));

    public Task<string> StartContainerAsync(string id, CancellationToken ct) => Task.FromResult($"started {id}");
    public Task<string> StopContainerAsync(string id, CancellationToken ct) => Task.FromResult($"stopped {id}");
    public Task<string> RestartContainerAsync(string id, CancellationToken ct) => Task.FromResult($"restarted {id}");
    public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult($"renamed {id}");

    public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default)
    {
        RemoveContainerCalls++;
        _createdContainers.Remove(id);
        return Task.FromResult($"removed {id}{(force ? " (force)" : string.Empty)}");
    }

    public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult(InspectContainerJson);
    public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct)
    {
        ContainerLogsCalls.Add((id, tail));
        return Task.FromResult(ContainerLogsResult);
    }
    public Task<string> GetImagesAsync(CancellationToken ct) => Task.FromResult("[]");
    public Task<string> PullImageAsync(string image, CancellationToken ct)
    {
        PullImageCalls++;
        PulledImages.Add(image);
        return Task.FromResult($"pulled {image}");
    }
    public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => Task.FromResult(string.Empty);
    public Task<string> RemoveImageAsync(string id, CancellationToken ct) => Task.FromResult($"removed {id}");
    public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult("{}");
    public Task<ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) =>
        Task.FromResult(new ImageIdentityEvidence(image, ImageId: $"sha256:{image}"));
    public Task<string> GetVolumesAsync(CancellationToken ct)
        => Task.FromResult(_createdVolumes.Count == 0
            ? "[]"
            : JsonSerializer.Serialize(_createdVolumes.Select(name => new { Name = name })));
    public Task<string> CreateVolumeAsync(string name, CancellationToken ct)
    {
        CreateVolumeCalls++;
        if (!_createdVolumes.Contains(name))
        {
            _createdVolumes.Add(name);
        }

        return Task.FromResult($"created {name}");
    }
    public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => CreateVolumeAsync(name, ct);
    public Task<string> RemoveVolumeAsync(string name, CancellationToken ct)
    {
        _createdVolumes.Remove(name);
        return Task.FromResult($"removed {name}");
    }
    public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");
    public Task<string> GetNetworksAsync(CancellationToken ct) => Task.FromResult("[]");
    public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => Task.FromResult($"created {name}");
    public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult($"created {name}");
    public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult($"{{ \"Name\": \"{name}\" }}");
    public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => Task.FromResult($"removed {name}");
    public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);

    public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>
        Task.FromResult(string.Empty);

    public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>
        Task.FromResult(string.Empty);

    public Task<string> RunContainerAsync(
        string image,
        string? name = null,
        IEnumerable<string>? ports = null,
        IEnumerable<string>? volumes = null,
        IEnumerable<string>? env = null,
        CancellationToken ct = default,
        string? network = null,
        string? entrypoint = null,
        string? command = null)
    {
        RunContainerCalls++;
        RunInvocations.Add(new IntegrationRunContainerInvocation(
            image,
            name,
            ports?.ToArray() ?? [],
            volumes?.ToArray() ?? [],
            env?.ToArray() ?? []));

        if (name is { Length: > 0 } && !_createdContainers.Contains(name))
        {
            _createdContainers.Add(name);
        }

        return Task.FromResult($"ran {image}");
    }
    public Task<string> RunContainerAsync(WinContainers.Core.ContainerRunSpec spec, CancellationToken ct) =>
        RunContainerAsync(spec.Image, spec.Name, spec.Ports, spec.Volumes, spec.Environment, ct, spec.Network, spec.Entrypoint, spec.Command);
    public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => Task.FromResult(string.Empty);

    public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default)
    {
        ExecShellCalls.Add((id, shellCommand, shell));
        return Task.FromResult(ExecShellResult);
    }
}

internal sealed class TestRequestLogger : WinContainers.Core.Models.IApiRequestLogger
{
    public bool McpEnabled { get; set; } = true;
    public bool AllowRemoteApiAccess { get; set; } = true;
    public bool McpLoggingEnabled { get; set; } = true;

    public List<string> McpLogs { get; } = [];

    public void LogRequest(string method, string path, string remoteIp, bool isRemote)
    {
    }

    public void LogMcpRequest(string methodInfo, string remoteIp, bool isRemote, string? outcome)
    {
        McpLogs.Add($"{methodInfo}|{outcome}");
    }
}


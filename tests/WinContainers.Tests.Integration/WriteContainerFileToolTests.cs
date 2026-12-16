using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using WinContainers.Service.Host;
using WinContainers.Service.Mcp;

namespace WinContainers.Tests.Integration;

[Collection(ServiceHostCollection.Name)]
public class WriteContainerFileToolTests : ServiceHostTestBase
{
    private const string RunningInspectJson =
        "{\"Id\":\"abc123def456\",\"Name\":\"/nginx-web\",\"State\":{\"Running\":true,\"Status\":\"running\"}}";

    [Fact]
    public async Task ServiceHost_WriteContainerFile_ShouldWriteApprovedContentWithoutShellInterpolation()
    {
        var driver = new IntegrationRecordingDriver
        {
            InspectContainerJson = RunningInspectJson,
            ExecShellResult = "WINCONTAINER_WRITE_OK"
        };
        string? approvalMessage = null;

        await WithHostAsync(driver, allow: true, message => approvalMessage = message, async client =>
        {
            const string content = "<h1>New design</h1> $(touch /tmp/pwned) 'quoted'";
            var result = await CallWriteAsync(client, "nginx-web", "/usr/share/nginx/html/index.html", content);

            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            result.IsError.Should().NotBeTrue(text);
            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(text);
            using var summary = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
            summary.RootElement.GetProperty("container").GetString().Should().Be("nginx-web");
            summary.RootElement.GetProperty("containerId").GetString().Should().Be("abc123def456");
            summary.RootElement.GetProperty("path").GetString().Should().Be("/usr/share/nginx/html/index.html");
            summary.RootElement.GetProperty("bytesWritten").GetInt32().Should().Be(Encoding.UTF8.GetByteCount(content));
            summary.RootElement.GetProperty("sha256").GetString().Should().Be(
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant());

            approvalMessage.Should().NotBeNull();
            approvalMessage.Should().Contain("nginx-web");
            approvalMessage.Should().Contain("/usr/share/nginx/html/index.html");
            approvalMessage.Should().Contain("permissions and ownership");
            approvalMessage.Should().NotContain("$(touch /tmp/pwned)");

            driver.ExecShellCalls.Should().HaveCount(3);
            driver.ExecShellCalls.Select(call => call.Id).Should().OnlyContain(id => id == "abc123def456");
            driver.ExecShellCalls.Select(call => call.Shell).Should().OnlyContain(shell => shell == "/bin/sh");
            var chunkCall = driver.ExecShellCalls.Single(call => call.Command.Contains("base64 -d", StringComparison.Ordinal));
            chunkCall.Command.Should().Contain(Convert.ToBase64String(Encoding.UTF8.GetBytes(content)));
            driver.ExecShellCalls.Select(call => call.Command).Should().NotContain(command => command.Contains("$(touch /tmp/pwned)", StringComparison.Ordinal));
            driver.ExecShellCalls[^1].Command.Should().Contain("mv -f");
        });
    }

    [Fact]
    public async Task ServiceHost_WriteContainerFile_ShouldPreservePermissionsAndOwnershipOfExistingTarget()
    {
        var driver = new IntegrationRecordingDriver
        {
            InspectContainerJson = RunningInspectJson,
            ExecShellResult = "WINCONTAINER_WRITE_OK"
        };

        await WithHostAsync(driver, allow: true, _ => { }, async client =>
        {
            var result = await CallWriteAsync(client, "nginx-web", "/etc/app/credentials.env", "secret");

            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(text);

            var stageCall = driver.ExecShellCalls[0].Command;
            stageCall.Should().Contain("umask 077");
            stageCall.Should().Contain(": > ");
            stageCall.Should().Contain("if [ -d '/etc/app/credentials.env' ]");

            var commitCall = driver.ExecShellCalls[^1].Command;
            commitCall.Should().Contain("chmod --reference='/etc/app/credentials.env'");
            commitCall.Should().Contain("chown --reference='/etc/app/credentials.env'");
            commitCall.Should().Contain("stat -c '%a'");
            commitCall.Should().Contain("stat -c '%u:%g'");
            commitCall.Should().Contain("mv -f");
        });
    }

    [Fact]
    public async Task ServiceHost_WriteContainerFile_ShouldChunkLargePayloadsWithinTheCommandLineLimit()
    {
        var driver = new IntegrationRecordingDriver
        {
            InspectContainerJson = RunningInspectJson,
            ExecShellResult = "WINCONTAINER_WRITE_OK"
        };
        var content = string.Concat(Enumerable.Repeat("0123456789abcdef", 8192));

        await WithHostAsync(driver, allow: true, _ => { }, async client =>
        {
            var result = await CallWriteAsync(client, "nginx-web", "/tmp/large.txt", content);

            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(text);
            using var summary = JsonDocument.Parse(envelope.RootElement.GetProperty("result").GetString()!);
            summary.RootElement.GetProperty("bytesWritten").GetInt32().Should().Be(Encoding.UTF8.GetByteCount(content));

            driver.ExecShellCalls.Should().HaveCountGreaterThan(3);
            driver.ExecShellCalls.Select(call => call.Command.Length).Should().OnlyContain(length => length < 30000);

            var chunks = driver.ExecShellCalls
                .Select(call => Regex.Match(call.Command, @"printf '%s' '([A-Za-z0-9+/=]*)' \| base64 -d >>"))
                .Where(match => match.Success)
                .Select(match => match.Groups[1].Value)
                .ToList();
            chunks.Should().HaveCountGreaterThan(1);
            Convert.FromBase64String(string.Concat(chunks)).Should().Equal(Encoding.UTF8.GetBytes(content));
            driver.ExecShellCalls[^1].Command.Should().Contain("mv -f");
        });
    }

    [Fact]
    public async Task ServiceHost_WriteContainerFile_ShouldRejectDirectoryTarget()
    {
        var driver = new IntegrationRecordingDriver
        {
            InspectContainerJson = RunningInspectJson,
            ExecShellResult = "WINCONTAINER_WRITE_FAILED_TARGET_DIRECTORY"
        };

        await WithHostAsync(driver, allow: true, _ => { }, async client =>
        {
            var result = await CallWriteAsync(client, "nginx-web", "/tmp/output", "content");

            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(text);
            envelope.RootElement.GetProperty("failure").GetProperty("reason").GetString()
                .Should().Be("target_is_directory");
            text.Should().Contain("directory");
            driver.ExecShellCalls.Should().ContainSingle();
        });
    }

    [Fact]
    public async Task ServiceHost_WriteContainerFile_ShouldNotWriteWhenApprovalIsDenied()
    {
        var driver = new IntegrationRecordingDriver
        {
            InspectContainerJson = RunningInspectJson,
            ExecShellResult = "WINCONTAINER_WRITE_OK"
        };

        await WithHostAsync(driver, allow: false, _ => { }, async client =>
        {
            var result = await CallWriteAsync(client, "nginx-web", "/tmp/index.html", "content");

            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(text);
            envelope.RootElement.GetProperty("failure").GetProperty("reason").GetString()
                .Should().Be("human_approval_denied");
            driver.ExecShellCalls.Should().BeEmpty();
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/path.html")]
    [InlineData("/etc/../etc/passwd")]
    [InlineData("/usr/share/nginx/html/")]
    public async Task ServiceHost_WriteContainerFile_ShouldRejectUnsafePaths(string path)
    {
        var driver = new IntegrationRecordingDriver
        {
            InspectContainerJson = RunningInspectJson,
            ExecShellResult = "WINCONTAINER_WRITE_OK"
        };

        await WithHostAsync(driver, allow: true, _ => { }, async client =>
        {
            var result = await CallWriteAsync(client, "nginx-web", path, "content");

            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(text);
            envelope.RootElement.GetProperty("failure").GetProperty("reason").GetString()
                .Should().Be("invalid_path");
            driver.ExecShellCalls.Should().BeEmpty();
        });
    }

    [Fact]
    public async Task ServiceHost_WriteContainerFile_ShouldRejectStoppedContainer()
    {
        var driver = new IntegrationRecordingDriver
        {
            InspectContainerJson = "{\"Id\":\"abc123def456\",\"Name\":\"/nginx-web\",\"State\":{\"Running\":false}}",
            ExecShellResult = "WINCONTAINER_WRITE_OK"
        };

        await WithHostAsync(driver, allow: true, _ => { }, async client =>
        {
            var result = await CallWriteAsync(client, "nginx-web", "/tmp/index.html", "content");

            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(text);
            envelope.RootElement.GetProperty("failure").GetProperty("reason").GetString()
                .Should().Be("container_unresolved");
            text.Should().Contain("not running");
            driver.ExecShellCalls.Should().BeEmpty();
        });
    }

    [Fact]
    public async Task ServiceHost_WriteContainerFile_ShouldRejectAmbiguousContainerReference()
    {
        var driver = new IntegrationRecordingDriver
        {
            InspectContainerJson =
                "[{\"Id\":\"abc123def456\",\"Name\":\"/nginx-web\",\"State\":{\"Running\":true}}," +
                "{\"Id\":\"abc123def789\",\"Name\":\"/nginx-admin\",\"State\":{\"Running\":true}}]",
            ExecShellResult = "WINCONTAINER_WRITE_OK"
        };

        await WithHostAsync(driver, allow: true, _ => { }, async client =>
        {
            var result = await CallWriteAsync(client, "abc123", "/tmp/index.html", "content");

            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(text);
            envelope.RootElement.GetProperty("failure").GetProperty("reason").GetString()
                .Should().Be("container_unresolved");
            text.Should().Contain("ambiguous");
            driver.ExecShellCalls.Should().BeEmpty();
        });
    }

    [Fact]
    public async Task ServiceHost_WriteContainerFile_ShouldRejectContentOverTheOneMiBLimit()
    {
        var driver = new IntegrationRecordingDriver
        {
            InspectContainerJson = RunningInspectJson,
            ExecShellResult = "WINCONTAINER_WRITE_OK"
        };

        await WithHostAsync(driver, allow: true, _ => { }, async client =>
        {
            var result = await CallWriteAsync(client, "nginx-web", "/tmp/index.html", new string('a', (1024 * 1024) + 1));

            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            using var envelope = JsonDocument.Parse(text);
            envelope.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(text);
            var failure = envelope.RootElement.GetProperty("failure");
            failure.GetProperty("reason").GetString().Should().Be("content_too_large");
            failure.GetProperty("limitBytes").GetInt32().Should().Be(1024 * 1024);
            driver.ExecShellCalls.Should().BeEmpty();
        });
    }

    [Fact]
    public async Task ServiceHost_WriteContainerFile_ShouldRejectUnauthorizedRequests()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");
        var app = ServiceHost.Build([], null, new IntegrationRecordingDriver());

        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            using var response = await client.PostAsync(
                "/mcp",
                CreateMcpToolCallRequest(
                    "write_container_file",
                    new { id = "nginx-web", path = "/tmp/index.html", content = "content" }));

            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    private static ValueTask<CallToolResult> CallWriteAsync(McpClient client, string id, string path, string content)
        => client.CallToolAsync(
            "write_container_file",
            new Dictionary<string, object?>
            {
                ["id"] = id,
                ["path"] = path,
                ["content"] = content
            });

    private static async Task WithHostAsync(
        IntegrationRecordingDriver driver,
        bool allow,
        Action<string> captureApprovalMessage,
        Func<McpClient, Task> test)
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);
        McpDestructiveConfirmationPolicy.SetEnabled(true);
        var app = ServiceHost.Build([], null, driver);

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
                            captureApprovalMessage(request?.Message ?? string.Empty);
                            return ValueTask.FromResult(new ElicitResult
                            {
                                Action = "accept",
                                Content = new Dictionary<string, JsonElement>
                                {
                                    ["Allow"] = JsonSerializer.SerializeToElement(allow ? "allow" : "deny")
                                }
                            });
                        }
                    }
                },
                NullLoggerFactory.Instance);

            await test(client);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;

namespace WinContainers.Tests.Integration;

/// <summary>
/// Host tests mutate the process-wide WINCONTAINERS_SERVICE_* environment variables, so the
/// classes that share this base must never run in parallel with each other.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ServiceHostCollection
{
    public const string Name = "ServiceHostEnvironment";
}

/// <summary>
/// Helpers shared by the ServiceHost test classes that drive the MCP endpoint over HTTP.
/// </summary>
public abstract class ServiceHostTestBase
{
    protected static Uri CreateLoopbackUri(string address)
    {
        var builder = new UriBuilder(address);

        if (IPAddress.TryParse(builder.Host, out var addressValue) &&
            (addressValue.Equals(IPAddress.Any) || addressValue.Equals(IPAddress.IPv6Any)))
        {
            builder.Host = "127.0.0.1";
        }

        return builder.Uri;
    }

    protected static StringContent CreateMcpToolsListRequest()
    {
        return new StringContent(
            """
            {"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}
            """,
            Encoding.UTF8,
            "application/json");
    }

    protected static async Task InitializeMcpAsync(HttpClient client)
    {
        using var response = await client.PostAsync(
            "/mcp",
            new StringContent(
                """
                {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"WinContainers.Tests","version":"1.0"}}}
                """,
                Encoding.UTF8,
                "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.TryGetValues("Mcp-Session-Id", out var values).Should().BeTrue();
        client.DefaultRequestHeaders.Add("Mcp-Session-Id", values!.Single());
    }

    protected static StringContent CreateMcpToolCallRequest(string toolName, object arguments)
    {
        return new StringContent(
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = Guid.NewGuid().ToString("N"),
                method = "tools/call",
                @params = new { name = toolName, arguments }
            }),
            Encoding.UTF8,
            "application/json");
    }

    protected static string ExtractMcpText(string body)
    {
        var dataLine = body
            .Split('\n')
            .Select(line => line.Trim())
            .First(line => line.StartsWith("data: ", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(dataLine["data: ".Length..]);
        return document.RootElement
            .GetProperty("result")
            .GetProperty("content")
            .EnumerateArray()
            .Single()
            .GetProperty("text")
            .GetString()!;
    }
}

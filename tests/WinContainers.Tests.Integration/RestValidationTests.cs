using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using WinContainers.Runtime;
using WinContainers.Service.Host;

namespace WinContainers.Tests.Integration;

[Collection(ServiceHostCollection.Name)]
public sealed class RestValidationTests : ServiceHostTestBase
{
    [Fact]
    public async Task ContainerEndpoints_ShouldSurfaceDriverValidationFailures()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var app = ServiceHost.Build(Array.Empty<string>(), null, new WslcDriver());

        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };

            using var start = await client.PostAsync("/api/containers/bad%20id/start", null);
            start.StatusCode.Should().Be(HttpStatusCode.OK);
            using (var doc = JsonDocument.Parse(await start.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("output").GetString().Should().StartWith("Validation error:");
            }

            using var exec = await client.PostAsJsonAsync(
                "/api/containers/bad%20id/exec",
                new { command = "ls" });
            exec.StatusCode.Should().Be(HttpStatusCode.OK);
            using (var doc = JsonDocument.Parse(await exec.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("output").GetString().Should().StartWith("Validation error:");
            }

            using var logs = await client.GetAsync("/api/containers/bad%20id/logs?tail=10");
            logs.StatusCode.Should().Be(HttpStatusCode.OK);
            using (var doc = JsonDocument.Parse(await logs.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("output").GetString().Should().StartWith("Validation error:");
            }
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }
}

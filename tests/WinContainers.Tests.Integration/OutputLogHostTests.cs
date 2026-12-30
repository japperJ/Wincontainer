using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using WinContainers.Core.Models;
using WinContainers.Service.Host;

namespace WinContainers.Tests.Integration;

[Collection(ServiceHostCollection.Name)]
public sealed class OutputLogHostTests : ServiceHostTestBase
{
    [Fact]
    public async Task OutputEndpoint_ReturnsAndClearsTheWincontainerOutputLog()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        var outputLog = new RecordingOutputLogger();
        outputLog.Write(OutputLogLevel.Warning, "Container started");
        var app = ServiceHost.Build([], requestLogger: outputLog);

        try
        {
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(address) };

            using var getResponse = await client.GetAsync("/api/output");
            getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var body = JsonDocument.Parse(await getResponse.Content.ReadAsStringAsync());
            var entry = body.RootElement.GetProperty("entries").EnumerateArray().Single();
            entry.GetProperty("level").GetString().Should().Be("Warning");
            entry.GetProperty("message").GetString().Should().Be("Container started");
            outputLog.RequestCount.Should().Be(0);

            using var clearResponse = await client.DeleteAsync("/api/output");
            clearResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            using var emptyResponse = await client.GetAsync("/api/output");
            using var emptyBody = JsonDocument.Parse(await emptyResponse.Content.ReadAsStringAsync());
            emptyBody.RootElement.GetProperty("entries").GetArrayLength().Should().Be(0);
            outputLog.RequestCount.Should().Be(0);
        }
        finally
        {
            await app.DisposeAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
        }
    }

    private sealed class RecordingOutputLogger : IOutputLog, IApiRequestLogger
    {
        private readonly OutputLog _log = new();

        public int RequestCount { get; private set; }
        public bool McpEnabled { get; set; } = true;
        public bool AllowRemoteApiAccess { get; set; } = true;
        public bool McpLoggingEnabled { get; set; }
        public IReadOnlyList<OutputLogEntry> Entries => _log.Entries;

        public void Write(OutputLogLevel level, string message) => _log.Write(level, message);

        public void Clear() => _log.Clear();

        public void LogRequest(string method, string path, string remoteIp, bool isRemote)
        {
            RequestCount++;
            Write(OutputLogLevel.Info, $"{method} {path}");
        }

        public void LogMcpRequest(string methodInfo, string remoteIp, bool isRemote, string? outcome) { }
    }
}

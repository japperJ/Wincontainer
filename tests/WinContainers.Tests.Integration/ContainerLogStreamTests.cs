using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using WinContainers.Runtime;
using WinContainers.Service.Host;

namespace WinContainers.Tests.Integration;

[Collection(ServiceHostCollection.Name)]
public sealed class ContainerLogStreamTests : ServiceHostTestBase
{
    [Fact]
    public async Task StreamEndpoint_ShouldWriteLogLinesAsServerSentEvents()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var streamer = new FakeContainerLogStreamer();
        var app = ServiceHost.Build(Array.Empty<string>(), logStreamerOverride: streamer);

        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };

            using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await client.GetAsync(
                "/api/containers/demo/logs/stream",
                HttpCompletionOption.ResponseHeadersRead,
                connectCts.Token);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");

            await using var body = await response.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(body);
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var stream = await streamer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            streamer.Emit("first line");
            streamer.Emit("second line");

            var observed = new List<string>();
            var first = await ReadSseEventAsync(reader, observed, readCts.Token);
            var second = await ReadSseEventAsync(reader, observed, readCts.Token);

            var context = string.Join(" | ", observed);
            first.Event.Should().Be("log", context);
            JsonDocument.Parse(first.Data!).RootElement.GetProperty("line").GetString().Should().Be("first line", context);
            second.Event.Should().Be("log", context);
            JsonDocument.Parse(second.Data!).RootElement.GetProperty("line").GetString().Should().Be("second line", context);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task StreamEndpoint_ShouldWriteAnExitEventWhenTheLogStreamCompletes()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var streamer = new FakeContainerLogStreamer();
        var app = ServiceHost.Build(Array.Empty<string>(), logStreamerOverride: streamer);

        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };

            using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await client.GetAsync(
                "/api/containers/demo/logs/stream",
                HttpCompletionOption.ResponseHeadersRead,
                connectCts.Token);

            await using var body = await response.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(body);
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var stream = await streamer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            stream.ExitCode = 1;
            stream.ErrorText = "Container 'demo' not found.";
            streamer.Complete();

            var observed = new List<string>();
            var exit = await ReadSseEventAsync(reader, observed, readCts.Token);

            var context = string.Join(" | ", observed);
            exit.Event.Should().Be("exit", context);
            using var document = JsonDocument.Parse(exit.Data!);
            document.RootElement.GetProperty("exitCode").GetInt32().Should().Be(1, context);
            document.RootElement.GetProperty("error").GetString().Should().Be("Container 'demo' not found.", context);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }
    [Fact]
    public async Task StreamEndpoint_ShouldCancelTheLogStreamWhenTheClientDisconnects()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var streamer = new FakeContainerLogStreamer();
        var app = ServiceHost.Build(Array.Empty<string>(), logStreamerOverride: streamer);

        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };

            using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await client.GetAsync(
                "/api/containers/demo/logs/stream",
                HttpCompletionOption.ResponseHeadersRead,
                connectCts.Token);

            var stream = await streamer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Dropping the response closes the connection, which aborts the request server-side.
            response.Dispose();
            client.Dispose();

            await stream.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            stream.WasCancelled.Should().BeTrue();
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }
    [Fact]
    public async Task LogsPollEndpoint_ShouldKeepReturningBufferedOutput()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var driver = new IntegrationRecordingDriver { ContainerLogsResult = "buffered logs" };
        var app = ServiceHost.Build(Array.Empty<string>(), null, driver);

        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };

            using var response = await client.GetAsync("/api/containers/demo/logs?tail=10");

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            document.RootElement.GetProperty("output").GetString().Should().Be("buffered logs");
            driver.ContainerLogsCalls.Should().ContainSingle().Which.Should().Be(("demo", 10));
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task StreamEndpoint_ShouldForwardTheSinceQueryToTheLogStreamer()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var streamer = new FakeContainerLogStreamer();
        var app = ServiceHost.Build(Array.Empty<string>(), logStreamerOverride: streamer);

        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };

            using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await client.GetAsync(
                "/api/containers/demo/logs/stream?since=2026-12-20T18%3A08%3A27Z",
                HttpCompletionOption.ResponseHeadersRead,
                connectCts.Token);

            response.StatusCode.Should().Be(HttpStatusCode.OK);

            var stream = await streamer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            streamer.LastSince.Should().Be(
                DateTimeOffset.Parse("2026-12-20T18:08:27Z", System.Globalization.CultureInfo.InvariantCulture));
            await stream.DisposeAsync();
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public async Task StreamEndpoint_ShouldReturn400WhenLogStreamerRejectsIdentifier()
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var streamer = new FakeContainerLogStreamer
        {
            StartException = new ArgumentException("A container id or name is required.")
        };
        var app = ServiceHost.Build(Array.Empty<string>(), logStreamerOverride: streamer);

        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };

            using var response = await client.GetAsync("/api/containers/bad%20id/logs/stream");

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            document.RootElement.GetProperty("error").GetString().Should().Contain("container id or name");
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    private static async Task<(string? Event, string? Data)> ReadSseEventAsync(
        StreamReader reader,
        List<string> observed,
        CancellationToken ct)
    {
        string? eventName = null;
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            observed.Add(line ?? "<EOF>");
            if (line is null)
            {
                return (null, null);
            }

            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                eventName = line["event: ".Length..];
                continue;
            }

            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                return (eventName, line["data: ".Length..]);
            }
        }
    }
}

internal sealed class FakeContainerLogStreamer : IContainerLogStreamer
{
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

    public TaskCompletionSource<FakeContainerLogStream> Started { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DateTimeOffset? LastSince { get; private set; }

    public Exception? StartException { get; init; }

    public Task<IContainerLogStream> StartLogStreamAsync(string id, DateTimeOffset? since, CancellationToken ct)
    {
        LastSince = since;
        if (StartException is not null)
            return Task.FromException<IContainerLogStream>(StartException);

        var stream = new FakeContainerLogStream(_lines.Reader, ct);
        Started.TrySetResult(stream);
        return Task.FromResult<IContainerLogStream>(stream);
    }

    public void Emit(string line) => _lines.Writer.TryWrite(line);

    public void Complete() => _lines.Writer.TryComplete();
}

internal sealed class FakeContainerLogStream : IContainerLogStream
{
    private readonly ChannelReader<string> _reader;
    private readonly CancellationToken _requestToken;

    public FakeContainerLogStream(ChannelReader<string> reader, CancellationToken requestToken)
    {
        _reader = reader;
        _requestToken = requestToken;
    }

    public TaskCompletionSource Disposed { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool WasCancelled => _requestToken.IsCancellationRequested;

    public int? ExitCode { get; set; }

    public string? ErrorText { get; set; }

    public IAsyncEnumerable<string> Lines => ReadLinesAsync();

    private async IAsyncEnumerable<string> ReadLinesAsync()
    {
        while (await _reader.WaitToReadAsync(_requestToken))
        {
            while (_reader.TryRead(out var line))
            {
                yield return line;
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        Disposed.TrySetResult();
        return ValueTask.CompletedTask;
    }
}

using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class WslcServiceClientStreamingTests
{
    private static string ReadAppSource(string relativePath) =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, relativePath)));

    [Fact]
    public void ServiceClientInterface_ShouldDeclareTheContainerLogStreamMethod()
    {
        var source = ReadAppSource("../../../../../src/WinContainers.App/Services/IWslcServiceClient.cs");

        source.Should().Contain("IAsyncEnumerable<string> GetContainerLogStreamAsync(");
    }

    [Fact]
    public void ContainerLogStreamMethod_ShouldReadServerSentEventsIncrementally()
    {
        var source = ReadAppSource("../../../../../src/WinContainers.App/Services/WslcServiceClient.cs");
        var start = source.IndexOf(
            "public async IAsyncEnumerable<string> GetContainerLogStreamAsync",
            StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);

        var end = source.IndexOf("public async Task<string> GetImagesAsync", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        var method = source[start..end];

        method.Should().Contain("HttpCompletionOption.ResponseHeadersRead");
        method.Should().Contain("text/event-stream");
        method.Should().Contain("ReadLineAsync");
        method.Should().Contain("new LogEventStreamParser()");
        method.Should().Contain("parser.TryAccept(line, out var logLine)");
    }
}

using System.Text.Json;
using FluentAssertions;
using WinContainers.Service.Host;

namespace WinContainers.Tests.Unit;

public sealed class SseLogEventTests
{
    [Fact]
    public void FormatLog_ShouldJsonEncodeLinesSoControlCharactersCannotBreakTheFraming()
    {
        const string line = "first\r\nsecond\0third \"quoted\"";

        var sse = SseLogEvent.FormatLog(line);

        sse.Should().StartWith("event: log\n");
        sse.Should().EndWith("\n\n");

        var dataLine = sse
            .Split('\n')
            .Single(part => part.StartsWith("data: ", StringComparison.Ordinal));
        dataLine.Should().NotContain("\r");

        using var document = JsonDocument.Parse(dataLine["data: ".Length..]);
        document.RootElement.GetProperty("line").GetString().Should().Be(line);
    }

    [Fact]
    public void FormatExit_ShouldReportTheExitCodeAndError()
    {
        var sse = SseLogEvent.FormatExit(2, "container not found");

        sse.Should().StartWith("event: exit\n");
        sse.Should().EndWith("\n\n");

        var dataLine = sse
            .Split('\n')
            .Single(part => part.StartsWith("data: ", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(dataLine["data: ".Length..]);
        document.RootElement.GetProperty("exitCode").GetInt32().Should().Be(2);
        document.RootElement.GetProperty("error").GetString().Should().Be("container not found");
    }

    [Fact]
    public void FormatExit_ShouldKeepUnknownExitDetailsNull()
    {
        var sse = SseLogEvent.FormatExit(null, null);

        var dataLine = sse
            .Split('\n')
            .Single(part => part.StartsWith("data: ", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(dataLine["data: ".Length..]);
        document.RootElement.GetProperty("exitCode").ValueKind.Should().Be(JsonValueKind.Null);
        document.RootElement.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
    }
}

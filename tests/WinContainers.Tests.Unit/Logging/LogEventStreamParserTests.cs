using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogEventStreamParserTests
{
    [Fact]
    public void LogEvent_YieldsItsLineField()
    {
        var parser = new LogEventStreamParser();

        parser.TryAccept("event: log", out _).Should().BeFalse();
        parser.TryAccept("data: {\"line\":\"hello\"}", out var line).Should().BeTrue();

        line.Should().Be("hello");
    }

    [Fact]
    public void DataWithoutAnEventName_IsTreatedAsALogLine()
    {
        var parser = new LogEventStreamParser();

        parser.TryAccept("data: plain text", out var line).Should().BeTrue();

        line.Should().Be("plain text");
    }

    [Fact]
    public void ExitEvent_IsIgnoredInsteadOfYieldedAsALogLine()
    {
        var parser = new LogEventStreamParser();

        parser.TryAccept("event: exit", out _).Should().BeFalse();
        parser.TryAccept("data: {\"exitCode\":1,\"error\":\"boom\"}", out var line).Should().BeFalse();

        line.Should().BeEmpty();
        parser.ExitCode.Should().Be(1);
        parser.ExitError.Should().Be("boom");
    }

    [Fact]
    public void BlankLine_EndsTheEventSoTheNextDataLineIsALogAgain()
    {
        var parser = new LogEventStreamParser();

        parser.TryAccept("event: exit", out _);
        parser.TryAccept("data: {\"exitCode\":0}", out _);
        parser.TryAccept(string.Empty, out _);

        parser.TryAccept("data: {\"line\":\"after\"}", out var line).Should().BeTrue();
        line.Should().Be("after");
    }

    [Fact]
    public void CommentAndUnknownFields_AreIgnored()
    {
        var parser = new LogEventStreamParser();

        parser.TryAccept(": connected", out _).Should().BeFalse();
        parser.TryAccept("retry: 1000", out _).Should().BeFalse();
        parser.TryAccept("id: 7", out _).Should().BeFalse();
    }
}

using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogLineTests
{
    [Fact]
    public void ByteCount_UsesUtf8BytesNotCharacters()
    {
        new LogLine("abc").ByteCount.Should().Be(3);
        new LogLine("é").ByteCount.Should().Be(2);
        new LogLine("").ByteCount.Should().Be(0);
    }

    [Fact]
    public void Normal_IsTheDefaultKind()
    {
        new LogLine("hello").Kind.Should().Be(LogLineKind.Normal);
    }

    [Fact]
    public void DropMarker_ReportsTheDroppedCount()
    {
        var marker = LogLine.DropMarker(42);

        marker.Kind.Should().Be(LogLineKind.DropMarker);
        marker.Text.Should().Be("... 42 older lines dropped ...");
    }

    [Fact]
    public void Separator_CarriesTheGivenText()
    {
        var separator = LogLine.Separator("--- restarted ---");

        separator.Kind.Should().Be(LogLineKind.Separator);
        separator.Text.Should().Be("--- restarted ---");
    }
}

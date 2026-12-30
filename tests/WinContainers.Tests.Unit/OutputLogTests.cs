using FluentAssertions;
using WinContainers.Core.Models;

namespace WinContainers.Tests.Unit;

public sealed class OutputLogTests
{
    [Fact]
    public void Entries_ShouldPreserveWriteOrderAndLevels()
    {
        var outputLog = new OutputLog();

        outputLog.Write(OutputLogLevel.Info, "Started");
        outputLog.Write(OutputLogLevel.Warning, "Waiting");

        outputLog.Entries.Should().Equal(
            new OutputLogEntry(OutputLogLevel.Info, "Started"),
            new OutputLogEntry(OutputLogLevel.Warning, "Waiting"));
    }

    [Fact]
    public void Entries_ShouldRetainOnlyTheMostRecentThousandEntries()
    {
        var outputLog = new OutputLog();

        for (var index = 0; index <= 1000; index++)
        {
            outputLog.Write(OutputLogLevel.Info, $"Entry {index}");
        }

        outputLog.Entries.Should().HaveCount(1000);
        outputLog.Entries[0].Message.Should().Be("Entry 1");
        outputLog.Entries[^1].Message.Should().Be("Entry 1000");
    }

    [Fact]
    public void Entries_ShouldBeSnapshotsAndClearShouldEmptyTheLog()
    {
        var outputLog = new OutputLog();
        outputLog.Write(OutputLogLevel.Error, "Failed");

        var snapshot = outputLog.Entries;
        outputLog.Clear();

        snapshot.Should().ContainSingle()
            .Which.Should().Be(new OutputLogEntry(OutputLogLevel.Error, "Failed"));
        outputLog.Entries.Should().BeEmpty();
    }
}

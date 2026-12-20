using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogBufferTests
{
    [Fact]
    public void Snapshot_IsEmptyForANewBuffer()
    {
        new LogBuffer(maxLines: 10, maxBytes: 1024).Snapshot().Should().BeEmpty();
    }

    [Fact]
    public void Append_KeepsLinesInOrder()
    {
        var buffer = new LogBuffer(maxLines: 10, maxBytes: 1024);

        buffer.Append(new LogLine("a"));
        buffer.Append(new LogLine("b"));
        buffer.Append(new LogLine("c"));

        buffer.Snapshot().Select(line => line.Text).Should().Equal("a", "b", "c");
        buffer.Count.Should().Be(3);
    }

    [Fact]
    public void Snapshot_IsAnIndependentCopy()
    {
        var buffer = new LogBuffer(maxLines: 10, maxBytes: 1024);
        buffer.Append(new LogLine("a"));

        var snapshot = (LogLine[])buffer.Snapshot();
        snapshot[0] = new LogLine("mutated");

        buffer.Snapshot()[0].Text.Should().Be("a");
    }

    [Fact]
    public void Append_EvictsTheOldestLinesAndKeepsOneDropMarker_WhenTheLineCapIsExceeded()
    {
        var buffer = new LogBuffer(maxLines: 3, maxBytes: long.MaxValue);

        foreach (var text in new[] { "l1", "l2", "l3", "l4", "l5" })
        {
            buffer.Append(new LogLine(text));
        }

        var snapshot = buffer.Snapshot();
        snapshot.Should().HaveCount(4);
        snapshot[0].Kind.Should().Be(LogLineKind.DropMarker);
        snapshot[0].Text.Should().Be("... 2 older lines dropped ...");
        snapshot.Skip(1).Select(line => line.Text).Should().Equal("l3", "l4", "l5");
        buffer.DroppedCount.Should().Be(2);
    }

    [Fact]
    public void Append_UpdatesTheDropMarkerCount_InsteadOfAccumulatingMarkers()
    {
        var buffer = new LogBuffer(maxLines: 3, maxBytes: long.MaxValue);

        for (var i = 1; i <= 7; i++)
        {
            buffer.Append(new LogLine($"l{i}"));
        }

        var snapshot = buffer.Snapshot();
        snapshot.Count(line => line.Kind == LogLineKind.DropMarker).Should().Be(1);
        snapshot[0].Text.Should().Be("... 4 older lines dropped ...");
        snapshot.Skip(1).Select(line => line.Text).Should().Equal("l5", "l6", "l7");
    }

    [Fact]
    public void Append_EvictsByUtf8ByteSize_WhenTheByteCapIsExceeded()
    {
        var buffer = new LogBuffer(maxLines: 100, maxBytes: 10);

        buffer.Append(new LogLine("12345"));
        buffer.Append(new LogLine("67890"));
        buffer.Append(new LogLine("abcde"));

        var snapshot = buffer.Snapshot();
        snapshot[0].Kind.Should().Be(LogLineKind.DropMarker);
        snapshot.Skip(1).Select(line => line.Text).Should().Equal("67890", "abcde");
        buffer.ByteCount.Should().Be(10);
    }

    [Fact]
    public void Append_CountsUtf8Bytes_NotCharacters()
    {
        var buffer = new LogBuffer(maxLines: 100, maxBytes: 3);

        buffer.Append(new LogLine("é"));
        buffer.Append(new LogLine("é"));

        buffer.DroppedCount.Should().Be(1);
        buffer.ByteCount.Should().Be(2);
    }

    [Fact]
    public void AppendRange_AppendsEveryLineAndTrimsOnce()
    {
        var buffer = new LogBuffer(maxLines: 4, maxBytes: long.MaxValue);

        buffer.AppendRange([new LogLine("a"), new LogLine("b"), new LogLine("c")]);

        buffer.Snapshot().Select(line => line.Text).Should().Equal("a", "b", "c");
    }

    [Fact]
    public void Clear_ResetsLinesBytesAndTheDropMarker()
    {
        var buffer = new LogBuffer(maxLines: 2, maxBytes: long.MaxValue);
        buffer.AppendRange([new LogLine("a"), new LogLine("b"), new LogLine("c")]);

        buffer.Clear();

        buffer.Snapshot().Should().BeEmpty();
        buffer.DroppedCount.Should().Be(0);
        buffer.ByteCount.Should().Be(0);
    }

    [Theory]
    [InlineData(0, 1024)]
    [InlineData(10, 0)]
    public void Constructor_RejectsNonPositiveCaps(int maxLines, long maxBytes)
    {
        var act = () => new LogBuffer(maxLines, maxBytes);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}

using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogSessionMirrorTests
{
    private static readonly LogSource ContainerSource = LogSource.Container("c1");

    [Fact]
    public async Task Mirror_SeedsFromTheSharedBuffer()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("seed-1\nseed-2\n");
        source.EnqueueStreamThenBlock();
        var session = CreateSession(source);
        using var subscription = session.Subscribe();
        await Eventually.UntilAsync(() => session.Snapshot().Count == 2, "the seed lines");

        using var mirror = new LogSessionMirror(session);

        mirror.Text.Should().Be($"seed-1{Environment.NewLine}seed-2");
    }

    [Fact]
    public async Task Mirror_FollowsLinesAppendedAfterItWasCreated()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenBlock("a", "b");
        var session = CreateSession(source);
        using var mirror = new LogSessionMirror(session);
        var changes = 0;
        mirror.Changed += (_, _) => Interlocked.Increment(ref changes);
        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => mirror.Text.EndsWith("b", StringComparison.Ordinal),
            "the mirror to follow the stream");

        mirror.Text.Should().Be($"a{Environment.NewLine}b");
        changes.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task TwoMirrors_OfTheSameSession_ShowTheSameText()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenBlock("one", "two");
        var session = CreateSession(source);
        using var first = new LogSessionMirror(session);
        using var second = new LogSessionMirror(session);
        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => second.Text.EndsWith("two", StringComparison.Ordinal),
            "the second mirror to follow the stream");

        first.Text.Should().Be(second.Text);
    }

    [Fact]
    public async Task Mirror_ReflectsClearAndTheDropMarker()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenBlock("a", "b", "c");
        var session = CreateSession(source, options: Options(maxLines: 2));
        using var mirror = new LogSessionMirror(session);
        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => mirror.Text.Contains("1 older lines dropped", StringComparison.Ordinal),
            "the drop marker to appear");
        mirror.Text.Should().Contain("b");
        mirror.Text.Should().Contain("c");

        session.Clear();

        mirror.Text.Should().BeEmpty();
    }

    [Fact]
    public async Task DisposedMirror_StopsFollowingTheSession()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenBlock("a");
        var session = CreateSession(source);
        var mirror = new LogSessionMirror(session);
        using var subscription = session.Subscribe();
        await Eventually.UntilAsync(() => mirror.Text == "a", "the first line");

        mirror.Dispose();
        session.Clear();

        mirror.Text.Should().Be("a");
    }

    [Fact]
    public async Task DisposedMirror_ReturnsTheCachedText_EvenWhenAChangeWasAlreadyPending()
    {
        // Models an in-flight change that marks the mirror dirty just before it is disposed:
        // the disposed mirror must never re-render from the (now cleared) live session.
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenBlock("a");
        var session = CreateSession(source);
        var mirror = new LogSessionMirror(session);
        using var subscription = session.Subscribe();
        await Eventually.UntilAsync(() => mirror.Text == "a", "the first line");

        session.Clear();
        mirror.Dispose();

        mirror.Text.Should().Be("a");
    }

    [Fact]
    public async Task DisposedMirror_DoesNotRaiseChangedForLaterSessionChanges()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenBlock("a");
        var session = CreateSession(source);
        var mirror = new LogSessionMirror(session);
        using var subscription = session.Subscribe();
        await Eventually.UntilAsync(() => mirror.Text == "a", "the first line");

        var changes = 0;
        mirror.Changed += (_, _) => Interlocked.Increment(ref changes);
        mirror.Dispose();
        session.Clear();

        changes.Should().Be(0);
    }

    private static LogSession CreateSession(FakeLogStreamSource source, LogSessionOptions? options = null)
        => new(ContainerSource, source, options ?? Options());

    private static LogSessionOptions Options(int maxLines = 5000)
        => new()
        {
            MaxLines = maxLines,
            DelayAsync = new RecordingDelay().DelayAsync,
        };
}

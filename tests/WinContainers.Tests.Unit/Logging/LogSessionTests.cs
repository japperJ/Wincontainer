using System.Collections.Concurrent;
using FluentAssertions;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

public sealed class LogSessionTests
{
    private static readonly LogSource ContainerSource = LogSource.Container("c1");

    [Fact]
    public async Task Subscribe_SeedsTheBufferWithTheConfiguredTail()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("seed-1\nseed-2\n");
        var session = CreateSession(source);

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(() => session.Snapshot().Count >= 2, "the seed lines");
        source.PollTails[0].Should().Be(500);
        session.Snapshot().Select(line => line.Text).Should().Equal("seed-1", "seed-2");
    }

    [Fact]
    public async Task Reattaching_ReSeedsWithoutDuplicatingTheBufferedTail()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("a\nb\nc\n");
        source.EnqueueStreamThenBlock();
        var session = CreateSession(source);

        var first = session.Subscribe();
        await Eventually.UntilAsync(() => session.Snapshot().Count == 3, "the seed lines");
        first.Dispose();
        await Eventually.UntilAsync(
            () => session.Status.State == LogConnectionState.Stopped,
            "the session to stop");

        source.EnqueuePollResult("a\nb\nc\nd\n");
        using var second = session.Subscribe();

        await Eventually.UntilAsync(() => session.Snapshot().Count == 4, "the re-seeded tail");
        session.Snapshot().Select(line => line.Text).Should().Equal("a", "b", "c", "d");
    }

    [Fact]
    public async Task Subscribe_StartsTheStreamOnce_AndTheLastUnsubscribeStopsIt()
    {
        var source = new FakeLogStreamSource();
        var session = CreateSession(source);

        var first = session.Subscribe();
        await Eventually.UntilAsync(() => source.StreamCalls == 1, "the stream to start");
        var streamToken = source.LastStreamToken;

        var second = session.Subscribe();
        source.StreamCalls.Should().Be(1);

        first.Dispose();
        streamToken.IsCancellationRequested.Should().BeFalse();
        session.Status.State.Should().Be(LogConnectionState.Streaming);

        second.Dispose();
        streamToken.IsCancellationRequested.Should().BeTrue();
        session.Status.State.Should().Be(LogConnectionState.Stopped);
    }

    [Fact]
    public async Task StreamLines_AreAppendedInOrder()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenBlock("a", "b", "c");
        var session = CreateSession(source);

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(() => session.Snapshot().Count == 3, "the streamed lines");
        session.Snapshot().Select(line => line.Text).Should().Equal("a", "b", "c");
        session.Snapshot().Should().OnlyContain(line => line.Kind == LogLineKind.Normal);
    }

    [Fact]
    public async Task StreamEnd_KeepsPriorLines_InsertsARestartSeparator_AndReconnects()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStream("a");
        source.EnqueueStreamThenBlock("b");
        var delay = new RecordingDelay();
        var session = CreateSession(source, delay: delay, options: Options(delay: delay, restartSeparator: "--- restarted ---"));

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Snapshot().Any(line => line.Text == "b"),
            "the second stream to deliver");

        var snapshot = session.Snapshot();
        snapshot.Select(line => line.Text).Should().Equal("a", "--- restarted ---", "b");
        snapshot[1].Kind.Should().Be(LogLineKind.Separator);
        delay.Requested.Should().Contain(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task FaultedStream_KeepsLinesWithoutARestartSeparator_AndReconnects()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenFail(new IOException("connection dropped"), "a");
        source.EnqueueStreamThenBlock("b");
        var delay = new RecordingDelay();
        var session = CreateSession(source, delay: delay, options: Options(delay: delay));

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Snapshot().Any(line => line.Text == "b"),
            "the reconnect to deliver the next line");
        session.Snapshot().Select(line => line.Text).Should().Equal("a", "b");
        session.Snapshot().Should().NotContain(line => line.Kind == LogLineKind.Separator);
    }

    [Fact]
    public async Task Reattaching_KeepsGenuineRepeatedLinesFromTheReSeed()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("tick\ntick\n");
        source.EnqueueStreamThenBlock();
        var session = CreateSession(source);

        var first = session.Subscribe();
        await Eventually.UntilAsync(() => session.Snapshot().Count == 2, "the seed lines");
        first.Dispose();
        await Eventually.UntilAsync(
            () => session.Status.State == LogConnectionState.Stopped,
            "the session to stop");

        source.EnqueuePollResult("tick\ntick\ntick\n");
        using var second = session.Subscribe();

        await Eventually.UntilAsync(() => session.Snapshot().Count == 3, "the repeated tick to be appended");
        session.Snapshot().Select(line => line.Text).Should().Equal("tick", "tick", "tick");
    }

    [Fact]
    public async Task FailedStreamAttempt_DoesNotAdvanceTheResumeTime()
    {
        var start = DateTimeOffset.Parse("2026-12-20T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var clock = new SteppingTimeProvider(start, TimeSpan.FromMinutes(1));
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("seed");
        source.EnqueueStreamFailure(new IOException("stream down"));
        source.EnqueueStreamThenBlock("live");
        var session = CreateSession(source, options: Options(timeProvider: clock));

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Snapshot().Any(line => line.Text == "live"),
            "the live line");
        source.StreamSinces.Should().HaveCountGreaterThanOrEqualTo(2);
        source.StreamSinces[0].Should().Be(start);
        source.StreamSinces[1].Should().Be(start);
    }

    [Fact]
    public async Task FaultedStreamAfterDelivery_ResumesFromTheLastDeliveredCursor()
    {
        var start = DateTimeOffset.Parse("2026-12-20T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var clock = new SteppingTimeProvider(start, TimeSpan.FromMinutes(1));
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("seed");
        source.EnqueueStreamThenFail(new IOException("dropped"), "a");
        source.EnqueueStreamThenBlock("b");
        var session = CreateSession(source, options: Options(timeProvider: clock));

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(() => source.StreamCalls >= 2, "the reconnect");
        source.StreamSinces.Should().HaveCountGreaterThanOrEqualTo(2);
        source.StreamSinces[0].Should().Be(start);
        source.StreamSinces[1].Should().Be(start.AddMinutes(1));
    }

    [Fact]
    public async Task StreamReplay_SkipsBufferedHistoryWithoutDuplicatingIt()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("a\nb\nc\n");
        source.EnqueueStreamThenBlock("b", "c", "d");
        var session = CreateSession(source);

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Snapshot().Any(line => line.Text == "d"),
            "the new streamed line");
        session.Snapshot().Select(line => line.Text).Should().Equal("a", "b", "c", "d");
    }

    [Fact]
    public async Task StreamReplay_SkipsOnlyTheShortestOverlapSoRepeatedNewLinesSurvive()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("tick\ntick\n");
        source.EnqueueStreamThenBlock("tick", "tick");
        var session = CreateSession(source);

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(() => session.Snapshot().Count == 3, "the repeated tick");
        session.Snapshot().Select(line => line.Text).Should().Equal("tick", "tick", "tick");
    }

    [Fact]
    public async Task RepeatedStreamFailures_FallBackToPolling_ThenFail()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult(string.Empty);
        source.EnqueueStreamFailure(new IOException("stream down"));
        source.EnqueueStreamFailure(new IOException("stream still down"));
        source.EnqueuePollResult("p1");
        source.EnqueuePollError(new IOException("poll down"));
        var statuses = new ConcurrentQueue<LogSessionStatus>();
        var session = CreateSession(source, options: Options(maxStreamAttemptsBeforePolling: 2, maxPollFailuresBeforeFailed: 1));
        session.StatusChanged += (_, e) => statuses.Enqueue(e.Status);

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Status.State == LogConnectionState.Failed,
            "the session to fail after polling fails");
        statuses.Select(status => status.State).Should().Equal(
            LogConnectionState.Streaming,
            LogConnectionState.Reconnecting,
            LogConnectionState.Streaming,
            LogConnectionState.Polling,
            LogConnectionState.Failed);
        session.Snapshot().Select(line => line.Text).Should().Contain("p1");
        session.Status.CanRetry.Should().BeTrue();
        session.Status.Message.Should().Be("poll down");
    }

    [Fact]
    public async Task PollFailures_EndInFailedWithRetry()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult(string.Empty);
        source.EnqueueStreamFailure(new IOException("stream down"));
        source.EnqueuePollError(new IOException("poll 1"));
        source.EnqueuePollError(new IOException("poll 2"));
        var session = CreateSession(source, options: Options(maxStreamAttemptsBeforePolling: 1, maxPollFailuresBeforeFailed: 2));

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Status.State == LogConnectionState.Failed,
            "the session to fail");
        session.Status.CanRetry.Should().BeTrue();
        session.Status.Message.Should().Be("poll 2");
    }

    [Fact]
    public async Task DeliveredStream_ResetsTheConsecutiveFailureCount()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult(string.Empty);
        source.EnqueueStreamFailure(new IOException("stream down 1"));
        source.EnqueueStreamFailure(new IOException("stream down 2"));
        source.EnqueueStream("healthy");
        source.EnqueuePollError(new IOException("poll down"));
        var statuses = new ConcurrentQueue<LogSessionStatus>();
        var session = CreateSession(
            source,
            options: Options(maxStreamAttemptsBeforePolling: 3, maxPollFailuresBeforeFailed: 1));
        session.StatusChanged += (_, e) => statuses.Enqueue(e.Status);

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => statuses.Any(status => status.State == LogConnectionState.Polling)
                || statuses.Count(status =>
                    status.State == LogConnectionState.Reconnecting && status.Attempt == 1) >= 2,
            "the attempt counter to reset after the healthy stream");
        statuses.Should().NotContain(status => status.State == LogConnectionState.Polling);
    }

    [Fact]
    public async Task RapidDetachAndReattach_NeverRunsTwoSessionLoopsAtOnce()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenBlock("a");
        var session = CreateSession(source);

        var first = session.Subscribe();
        await Eventually.UntilAsync(() => source.StreamCalls == 1, "the first stream");
        first.Dispose();

        using var second = session.Subscribe();
        await Eventually.UntilAsync(() => source.StreamCalls == 2, "the second stream");

        source.MaxConcurrentStreams.Should().Be(1);
    }

    [Fact]
    public async Task Retry_StartsASecondRunOnlyFromFailed()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult(string.Empty);
        source.EnqueueStreamFailure(new IOException("stream down"));
        source.EnqueuePollError(new IOException("poll down"));
        var session = CreateSession(source, options: Options(maxStreamAttemptsBeforePolling: 1, maxPollFailuresBeforeFailed: 1));

        using var subscription = session.Subscribe();
        await Eventually.UntilAsync(
            () => session.Status.State == LogConnectionState.Failed,
            "the session to fail");

        session.Retry().Should().BeTrue();

        await Eventually.UntilAsync(
            () => session.Status.State == LogConnectionState.Streaming,
            "the retried stream to start");
        session.Retry().Should().BeFalse();
    }

    [Fact]
    public async Task UnavailableSource_FailsWithoutRetry()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollError(new LogSourceUnavailableException("Container removed"));
        var session = CreateSession(source);

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Status.State == LogConnectionState.Failed,
            "the session to report the unavailable source");
        session.Status.CanRetry.Should().BeFalse();
        session.Status.Message.Should().Be("Container removed");
    }

    [Fact]
    public async Task UnavailableSource_ReportsRemoval()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollError(new LogSourceUnavailableException("Container 'c1' no longer exists."));
        var session = CreateSession(source);

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Status.IsRemoved,
            "the session to report the removed source");
        session.Status.State.Should().Be(LogConnectionState.Failed);
        session.Status.CanRetry.Should().BeFalse();
    }

    [Fact]
    public async Task UnavailableStream_ReportsRemoval()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult(string.Empty);
        source.EnqueueStreamFailure(new LogSourceUnavailableException("Container 'c1' no longer exists."));
        var session = CreateSession(source);

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Status.IsRemoved,
            "the session to report the removed stream");
        session.Status.State.Should().Be(LogConnectionState.Failed);
        session.Status.CanRetry.Should().BeFalse();
    }

    [Fact]
    public async Task Clear_EmptiesTheBufferButKeepsTheStreamAttached()
    {
        var source = new FakeLogStreamSource();
        source.EnqueueStreamThenBlock("a", "b");
        var session = CreateSession(source);

        using var subscription = session.Subscribe();
        await Eventually.UntilAsync(() => session.Snapshot().Count == 2, "the streamed lines");

        session.Clear();

        session.Snapshot().Should().BeEmpty();
        session.Status.State.Should().Be(LogConnectionState.Streaming);
        source.LastStreamToken.IsCancellationRequested.Should().BeFalse();
    }

    [Fact]
    public async Task LinesAppended_ReportsSeedAndStreamLines()
    {
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("seed");
        source.EnqueueStreamThenBlock("live");
        var appended = new ConcurrentQueue<string>();
        var session = CreateSession(source);
        session.LinesAppended += (_, e) =>
        {
            foreach (var line in e.Lines)
            {
                appended.Enqueue(line.Text);
            }
        };

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(() => appended.Contains("live"), "the streamed line event");
        appended.Should().Contain("seed");
    }

    [Fact]
    public async Task StreamConnection_AsksOnlyForLinesSinceTheFeedStarted()
    {
        var clock = new FixedTimeProvider(
            DateTimeOffset.Parse("2026-12-20T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var source = new FakeLogStreamSource();
        source.EnqueuePollResult("seed");
        source.EnqueueStreamThenBlock("live");
        var session = CreateSession(source, options: Options(timeProvider: clock));

        using var subscription = session.Subscribe();

        await Eventually.UntilAsync(
            () => session.Snapshot().Any(line => line.Text == "live"),
            "the streamed line");
        source.StreamSinces.Should().NotBeEmpty();
        source.StreamSinces.Should().OnlyContain(since => since == clock.GetUtcNow());
    }

    private static LogSession CreateSession(
        FakeLogStreamSource source,
        RecordingDelay? delay = null,
        LogSessionOptions? options = null)
        => new(ContainerSource, source, options ?? Options(delay: delay));

    private static LogSessionOptions Options(
        int maxStreamAttemptsBeforePolling = 5,
        int maxPollFailuresBeforeFailed = 5,
        RecordingDelay? delay = null,
        string restartSeparator = "──────── container restarted ────────",
        TimeProvider? timeProvider = null)
        => new()
        {
            MaxStreamAttemptsBeforePolling = maxStreamAttemptsBeforePolling,
            MaxPollFailuresBeforeFailed = maxPollFailuresBeforeFailed,
            RestartSeparator = restartSeparator,
            DelayAsync = (delay ?? new RecordingDelay()).DelayAsync,
            TimeProvider = timeProvider ?? TimeProvider.System,
        };

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SteppingTimeProvider(DateTimeOffset start, TimeSpan step) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow()
        {
            var current = _now;
            _now += step;
            return current;
        }
    }
}

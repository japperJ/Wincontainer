namespace WinContainers.Core.Logging;

/// <summary>Event payload carrying the lines a Log Session just appended.</summary>
public sealed class LogLinesEventArgs(IReadOnlyList<LogLine> lines) : EventArgs
{
    public IReadOnlyList<LogLine> Lines { get; } = lines;
}

/// <summary>Event payload carrying a Log Session's new connection status.</summary>
public sealed class LogSessionStatusEventArgs(LogSessionStatus status) : EventArgs
{
    public LogSessionStatus Status { get; } = status;
}

/// <summary>
/// One shared log feed per <see cref="LogSource"/>: it owns the bounded buffer, the stream
/// source and the connection state machine, and is reference counted by its subscribers.
/// The first subscriber attaches the stream and the last one detaches it.
/// </summary>
/// <remarks>
/// Buffer and status events are raised on the thread running the session loop, not on a UI
/// thread. Consumers marshal them to their own dispatcher. The buffer survives detaching, so a
/// later subscriber re-attaches to the same session without losing lines.
/// </remarks>
public sealed class LogSession : IDisposable
{
    private readonly object _gate = new();
    private readonly object _appendGate = new();
    private readonly LogBuffer _buffer;
    private readonly ILogStreamSource _source;
    private readonly LogSessionOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private int _subscribers;
    private CancellationTokenSource? _runCts;
    private Task _runTask = Task.CompletedTask;
    private LogSessionStatus _status = LogSessionStatus.Stopped;
    private DateTimeOffset? _resumeSince;

    public LogSession(LogSource source, ILogStreamSource streamSource, LogSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(streamSource);

        Source = source;
        _source = streamSource;
        _options = options ?? new LogSessionOptions();
        _buffer = new LogBuffer(_options.MaxLines, _options.MaxBytes);
        _delay = _options.DelayAsync ?? ((delay, ct) => Task.Delay(delay, _options.TimeProvider, ct));
    }

    /// <summary>The source this session reads.</summary>
    public LogSource Source { get; }

    /// <summary>Interval between polls once the session falls back to polling.</summary>
    public TimeSpan PollInterval => _options.PollInterval;

    /// <summary>Current connection status.</summary>
    public LogSessionStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    /// <summary>Number of attached subscribers.</summary>
    public int SubscriberCount
    {
        get
        {
            lock (_gate)
            {
                return _subscribers;
            }
        }
    }

    /// <summary>Raised with each batch of lines appended to the buffer.</summary>
    public event EventHandler<LogLinesEventArgs>? LinesAppended;

    /// <summary>Raised when the connection status changes.</summary>
    public event EventHandler<LogSessionStatusEventArgs>? StatusChanged;

    /// <summary>Raised after <see cref="Clear"/> empties the buffer.</summary>
    public event EventHandler? BufferCleared;

    /// <summary>Immutable copy of the buffered lines, drop marker first when present.</summary>
    public IReadOnlyList<LogLine> Snapshot() => _buffer.Snapshot();

    /// <summary>
    /// Attaches a view to the session. The first subscription starts the stream loop; dispose
    /// the returned handle to detach.
    /// </summary>
    public IDisposable Subscribe()
    {
        CancellationTokenSource? started = null;
        Task previous = Task.CompletedTask;
        lock (_gate)
        {
            _subscribers++;
            if (_subscribers == 1 && _runCts is null)
            {
                started = new CancellationTokenSource();
                _runCts = started;
                previous = _runTask;
                _status = new LogSessionStatus(LogConnectionState.Streaming);
            }
        }

        if (started is not null)
        {
            StatusChanged?.Invoke(
                this, new LogSessionStatusEventArgs(new LogSessionStatus(LogConnectionState.Streaming)));
            StartRun(previous, started);
        }

        return new Subscription(this);
    }

    /// <summary>Restarts a failed session. Returns false when there is nothing to retry.</summary>
    public bool Retry()
    {
        CancellationTokenSource cts;
        CancellationTokenSource? priorCts;
        Task previous;
        lock (_gate)
        {
            if (_subscribers == 0 || _status.State != LogConnectionState.Failed)
            {
                return false;
            }

            priorCts = _runCts;
            cts = new CancellationTokenSource();
            _runCts = cts;
            previous = _runTask;
            _status = new LogSessionStatus(LogConnectionState.Streaming);
        }

        CancelQuietly(priorCts);
        StatusChanged?.Invoke(
            this, new LogSessionStatusEventArgs(new LogSessionStatus(LogConnectionState.Streaming)));
        StartRun(previous, cts);
        return true;
    }

    /// <summary>Empties the buffer without touching the stream.</summary>
    public void Clear()
    {
        lock (_appendGate)
        {
            _buffer.Clear();
        }

        BufferCleared?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _runCts;
            _runCts = null;
            _subscribers = 0;
            _status = LogSessionStatus.Stopped;
        }

        CancelQuietly(cts);
    }

    private void Unsubscribe()
    {
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (_subscribers == 0)
            {
                return;
            }

            _subscribers--;
            if (_subscribers == 0)
            {
                cts = _runCts;
                _runCts = null;
                _status = LogSessionStatus.Stopped;
            }
        }

        if (cts is not null)
        {
            CancelQuietly(cts);
            StatusChanged?.Invoke(this, new LogSessionStatusEventArgs(LogSessionStatus.Stopped));
        }
    }

    private void StartRun(Task previous, CancellationTokenSource cts)
    {
        // Run after the prior loop has wound down so detach/attach can never run two loops
        // over the same buffer at once.
        var run = RunAfterAsync(previous, cts);
        lock (_gate)
        {
            _runTask = run;
        }
    }

    private async Task RunAfterAsync(Task previous, CancellationTokenSource cts)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
            // The previous loop already reported its own outcome.
        }

        try
        {
            await RunAsync(cts.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_runCts, cts))
                {
                    _runCts = null;
                }
            }

            // This run owns its token source; disposing it here covers replaced and
            // cancelled instances instead of leaking one per retry/reattach.
            cts.Dispose();
        }
    }

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The owning run already finished and disposed the token source.
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await RunCoreAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Detaching cancels the loop; the unsubscribe path already reported Stopped.
        }
        catch (Exception ex)
        {
            SetLoopStatus(
                new LogSessionStatus(LogConnectionState.Failed, Message: ex.Message, CanRetry: true), ct);
        }
    }

    private async Task RunCoreAsync(CancellationToken ct)
    {
        var seedStartedAt = _options.TimeProvider.GetUtcNow();
        if (!await TrySeedAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        _resumeSince = seedStartedAt;
        var streamAttempt = 0;
        while (!ct.IsCancellationRequested)
        {
            SetLoopStatus(new LogSessionStatus(LogConnectionState.Streaming, streamAttempt), ct);
            var (outcome, delivered) = await ConsumeStreamAsync(ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || outcome == StreamOutcome.Unavailable)
            {
                return;
            }

            if (delivered > 0)
            {
                _resumeSince = _options.TimeProvider.GetUtcNow();
                if (outcome == StreamOutcome.Ended)
                {
                    // A clean end after lines means the container stopped or restarted; a
                    // faulted stream is a dropped connection and adds no restart marker.
                    AppendLines([LogLine.Separator(_options.RestartSeparator)]);
                }

                // Only genuinely new lines prove the stream healthy; a reconnect that only
                // replayed buffered history must keep backing off until polling takes over.
                streamAttempt = 0;
            }

            streamAttempt++;
            if (streamAttempt >= _options.MaxStreamAttemptsBeforePolling)
            {
                await PollUntilFailedAsync(ct).ConfigureAwait(false);
                return;
            }

            SetLoopStatus(new LogSessionStatus(LogConnectionState.Reconnecting, streamAttempt), ct);
            await _delay(BackoffFor(streamAttempt), ct).ConfigureAwait(false);
        }
    }

    private async Task<bool> TrySeedAsync(CancellationToken ct)
    {
        try
        {
            var text = await _source.PollAsync(Source, _options.SeedTail, ct).ConfigureAwait(false);

            // A re-attached session keeps its buffer, so skip the part of the tail it already has.
            AppendPollText(text);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (LogSourceUnavailableException ex)
        {
            SetLoopStatus(LogSessionStatus.Removed(ex.Message), ct);
            return false;
        }
        catch
        {
            // Seeding is best effort; the follow stream may still succeed.
            return true;
        }
    }

    private async Task<(StreamOutcome Outcome, int Delivered)> ConsumeStreamAsync(CancellationToken ct)
    {
        var delivered = 0;
        try
        {
            await foreach (var line in _source.StreamAsync(Source, _resumeSince, ct)
                               .WithCancellation(ct)
                               .ConfigureAwait(false))
            {
                AppendLines([new LogLine(line)]);
                delivered++;
            }

            return (StreamOutcome.Ended, delivered);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (LogSourceUnavailableException ex)
        {
            SetLoopStatus(LogSessionStatus.Removed(ex.Message), ct);
            return (StreamOutcome.Unavailable, delivered);
        }
        catch
        {
            return (StreamOutcome.Faulted, delivered);
        }
    }

    private async Task PollUntilFailedAsync(CancellationToken ct)
    {
        var failures = 0;
        SetLoopStatus(new LogSessionStatus(LogConnectionState.Polling), ct);

        while (!ct.IsCancellationRequested)
        {
            await _delay(_options.PollInterval, ct).ConfigureAwait(false);

            try
            {
                var text = await _source.PollAsync(Source, _options.SeedTail, ct).ConfigureAwait(false);
                AppendPollText(text);
                if (failures > 0)
                {
                    failures = 0;
                    SetLoopStatus(new LogSessionStatus(LogConnectionState.Polling), ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (LogSourceUnavailableException ex)
            {
                SetLoopStatus(LogSessionStatus.Removed(ex.Message), ct);
                return;
            }
            catch (Exception ex)
            {
                failures++;
                if (failures >= _options.MaxPollFailuresBeforeFailed)
                {
                    SetLoopStatus(
                        new LogSessionStatus(LogConnectionState.Failed, failures, ex.Message, CanRetry: true), ct);
                    return;
                }

                SetLoopStatus(new LogSessionStatus(LogConnectionState.Polling, failures, ex.Message), ct);
            }
        }
    }

    private void SetLoopStatus(LogSessionStatus status, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return;
        }

        lock (_gate)
        {
            if (_status == status)
            {
                return;
            }

            _status = status;
        }

        StatusChanged?.Invoke(this, new LogSessionStatusEventArgs(status));
    }

    /// <summary>
    /// Appends a polled tail, skipping the polled prefix that overlaps the buffered tail. The
    /// overlap compares whole lines so genuine consecutive duplicate lines are still appended.
    /// </summary>
    private void AppendPollText(string? text)
    {
        var lines = SplitLines(text);
        if (lines.Count == 0)
        {
            return;
        }

        int skip;
        lock (_appendGate)
        {
            skip = OverlapSkipCount(_buffer.TailNormalTexts(lines.Count), lines);
        }

        if (skip < lines.Count)
        {
            AppendLines(lines.Skip(skip).Select(line => new LogLine(line)).ToArray());
        }
    }

    /// <summary>
    /// Finds where the buffered tail ends inside the polled text and returns the number of
    /// polled lines up to and including that point. The earliest matching position wins so
    /// repeated identical lines after the overlap stay new.
    /// </summary>
    private static int OverlapSkipCount(IReadOnlyList<string> buffered, IReadOnlyList<string> polled)
    {
        var max = Math.Min(buffered.Count, polled.Count);
        for (var length = max; length > 0; length--)
        {
            var bufferStart = buffered.Count - length;
            for (var end = length - 1; end < polled.Count; end++)
            {
                var matches = true;
                for (var i = 0; i < length; i++)
                {
                    if (!string.Equals(
                            buffered[bufferStart + i],
                            polled[end - length + 1 + i],
                            StringComparison.Ordinal))
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    return end + 1;
                }
            }
        }

        return 0;
    }

    private void AppendLines(IReadOnlyList<LogLine> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        lock (_appendGate)
        {
            _buffer.AppendRange(lines);
        }

        LinesAppended?.Invoke(this, new LogLinesEventArgs(lines));
    }

    private TimeSpan BackoffFor(int attempt)
    {
        var backoff = _options.ReconnectBackoff;
        if (backoff.Count == 0)
        {
            return TimeSpan.FromSeconds(1);
        }

        var index = Math.Min(Math.Max(attempt - 1, 0), backoff.Count - 1);
        return backoff[index];
    }

    private static IReadOnlyList<string> SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var parts = normalized.Split('\n');
        var count = parts.Length;
        if (count > 0 && parts[count - 1].Length == 0)
        {
            count--;
        }

        if (count == 0)
        {
            return [];
        }

        var lines = new string[count];
        Array.Copy(parts, lines, count);
        return lines;
    }

    private enum StreamOutcome
    {
        Ended,
        Faulted,
        Unavailable,
    }

    private sealed class Subscription(LogSession session) : IDisposable
    {
        private LogSession? _session = session;

        public void Dispose() => Interlocked.Exchange(ref _session, null)?.Unsubscribe();
    }
}

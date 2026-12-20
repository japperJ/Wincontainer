using System.Runtime.CompilerServices;
using WinContainers.Core.Logging;

namespace WinContainers.Tests.Unit.Logging;

/// <summary>
/// Scriptable <see cref="ILogStreamSource"/>. Queued stream scripts are served in order;
/// when the queue is empty the stream stays open until cancelled, which models a healthy
/// live feed.
/// </summary>
internal sealed class FakeLogStreamSource : ILogStreamSource
{
    private readonly object _gate = new();
    private readonly Queue<StreamScript> _streams = new();
    private readonly Queue<PollOutcome> _polls = new();
    private readonly List<int> _pollTails = new();

    private readonly List<DateTimeOffset?> _streamSinces = new();

    private int _streamCalls;
    private int _activeStreams;
    private int _maxConcurrentStreams;
    private CancellationToken _lastStreamToken;

    public int StreamCalls
    {
        get
        {
            lock (_gate)
            {
                return _streamCalls;
            }
        }
    }

    /// <summary>Highest number of stream enumerations that were active at the same time.</summary>
    public int MaxConcurrentStreams
    {
        get
        {
            lock (_gate)
            {
                return _maxConcurrentStreams;
            }
        }
    }

    public CancellationToken LastStreamToken
    {
        get
        {
            lock (_gate)
            {
                return _lastStreamToken;
            }
        }
    }

    public IReadOnlyList<int> PollTails
    {
        get
        {
            lock (_gate)
            {
                return _pollTails.ToArray();
            }
        }
    }

    /// <summary>The lower bound passed to each stream call, in call order.</summary>
    public IReadOnlyList<DateTimeOffset?> StreamSinces
    {
        get
        {
            lock (_gate)
            {
                return _streamSinces.ToArray();
            }
        }
    }

    public void EnqueueStream(params string[] lines)
    {
        lock (_gate)
        {
            _streams.Enqueue(new StreamScript(lines, Error: null, BlockAfter: false));
        }
    }

    public void EnqueueStreamThenBlock(params string[] lines)
    {
        lock (_gate)
        {
            _streams.Enqueue(new StreamScript(lines, Error: null, BlockAfter: true));
        }
    }

    public void EnqueueStreamFailure(Exception error)
    {
        lock (_gate)
        {
            _streams.Enqueue(new StreamScript([], error, BlockAfter: false));
        }
    }

    public void EnqueueStreamThenFail(Exception error, params string[] lines)
    {
        lock (_gate)
        {
            _streams.Enqueue(new StreamScript(lines, error, BlockAfter: false));
        }
    }

    public void EnqueuePollResult(string text)
    {
        lock (_gate)
        {
            _polls.Enqueue(new PollOutcome(text, Error: null));
        }
    }

    public void EnqueuePollError(Exception error)
    {
        lock (_gate)
        {
            _polls.Enqueue(new PollOutcome(Text: string.Empty, error));
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(
        LogSource source,
        DateTimeOffset? since,
        [EnumeratorCancellation] CancellationToken ct)
    {
        StreamScript script;
        lock (_gate)
        {
            _streamCalls++;
            _streamSinces.Add(since);
            _lastStreamToken = ct;
            _activeStreams++;
            _maxConcurrentStreams = Math.Max(_maxConcurrentStreams, _activeStreams);
            script = _streams.Count > 0
                ? _streams.Dequeue()
                : new StreamScript([], Error: null, BlockAfter: true);
        }

        try
        {
            foreach (var line in script.Lines)
            {
                ct.ThrowIfCancellationRequested();
                yield return line;
            }

            if (script.Error is not null)
            {
                throw script.Error;
            }

            if (script.BlockAfter)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
        }
        finally
        {
            lock (_gate)
            {
                _activeStreams--;
            }
        }
    }

    public Task<string> PollAsync(LogSource source, int tail, CancellationToken ct)
    {
        lock (_gate)
        {
            _pollTails.Add(tail);
            if (_polls.Count == 0)
            {
                return Task.FromResult(string.Empty);
            }

            var outcome = _polls.Dequeue();
            return outcome.Error is null
                ? Task.FromResult(outcome.Text)
                : Task.FromException<string>(outcome.Error);
        }
    }

    private sealed record StreamScript(IReadOnlyList<string> Lines, Exception? Error, bool BlockAfter);

    private sealed record PollOutcome(string Text, Exception? Error);
}

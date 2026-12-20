namespace WinContainers.Core.Logging;

/// <summary>
/// Maps each <see cref="LogSource"/> to at most one <see cref="LogSession"/>, so the in-app view
/// and every detached window share the same buffer and stream. Thread-safe.
/// </summary>
public sealed class LogSessionRegistry : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<LogSource, LogSession> _sessions = [];
    private readonly Dictionary<LogSource, long> _lastUsed = [];
    private readonly ILogStreamSource _source;
    private readonly LogSessionOptions _options;
    private long _clock;

    public LogSessionRegistry(ILogStreamSource source, LogSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        _source = source;
        _options = options ?? new LogSessionOptions();
    }

    /// <summary>Returns the session for a source, creating it on first use.</summary>
    public LogSession GetOrCreate(LogSource source)
    {
        LogSession session;
        List<LogSession>? evicted = null;
        lock (_gate)
        {
            if (_sessions.TryGetValue(source, out var existing))
            {
                _lastUsed[source] = ++_clock;
                return existing;
            }

            session = new LogSession(source, _source, _options);
            _sessions.Add(source, session);
            _lastUsed[source] = ++_clock;
            evicted = PruneLocked(keep: source);
        }

        if (evicted is not null)
        {
            foreach (var item in evicted)
            {
                item.Dispose();
            }
        }

        return session;
    }

    /// <summary>Finds an existing session without creating one.</summary>
    public bool TryGet(LogSource source, out LogSession session)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(source, out session!);
        }
    }

    /// <summary>Snapshot of every live session.</summary>
    public IReadOnlyCollection<LogSession> Sessions
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Values.ToArray();
            }
        }
    }

    /// <summary>Drops and disposes the session for a source.</summary>
    public bool Remove(LogSource source)
    {
        LogSession? session;
        lock (_gate)
        {
            if (!_sessions.Remove(source, out session))
            {
                return false;
            }

            _lastUsed.Remove(source);
        }

        session.Dispose();
        return true;
    }

    /// <summary>
    /// Evicts least recently used sessions beyond the retention cap and returns them so the
    /// caller can dispose them outside the registry lock. A just-closed view is the most
    /// recently used entry, so re-attaching to it is preserved; an actively subscribed session
    /// is never evicted.
    /// </summary>
    private List<LogSession>? PruneLocked(LogSource keep)
    {
        List<LogSession>? evicted = null;

        while (_sessions.Count > _options.MaxRetainedSessions)
        {
            LogSource? victim = null;
            var oldest = long.MaxValue;
            foreach (var (source, session) in _sessions)
            {
                if (source == keep || session.SubscriberCount > 0)
                {
                    continue;
                }

                var used = _lastUsed[source];
                if (used < oldest)
                {
                    oldest = used;
                    victim = source;
                }
            }

            if (victim is null)
            {
                // Everything retained is attached (or the entry being returned).
                break;
            }

            var evictedSession = _sessions[victim.Value];
            _sessions.Remove(victim.Value);
            _lastUsed.Remove(victim.Value);
            (evicted ??= []).Add(evictedSession);
        }

        return evicted;
    }

    public void Dispose()
    {
        LogSession[] sessions;
        lock (_gate)
        {
            sessions = _sessions.Values.ToArray();
            _sessions.Clear();
        }

        foreach (var session in sessions)
        {
            session.Dispose();
        }
    }
}

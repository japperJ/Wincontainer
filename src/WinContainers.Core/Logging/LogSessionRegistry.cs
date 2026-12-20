namespace WinContainers.Core.Logging;

/// <summary>
/// Maps each <see cref="LogSource"/> to at most one <see cref="LogSession"/>, so the in-app view
/// and every detached window share the same buffer and stream. Thread-safe.
/// </summary>
public sealed class LogSessionRegistry : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<LogSource, LogSession> _sessions = [];
    private readonly ILogStreamSource _source;
    private readonly LogSessionOptions _options;

    public LogSessionRegistry(ILogStreamSource source, LogSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        _source = source;
        _options = options ?? new LogSessionOptions();
    }

    /// <summary>Returns the session for a source, creating it on first use.</summary>
    public LogSession GetOrCreate(LogSource source)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(source, out var existing))
            {
                return existing;
            }

            var session = new LogSession(source, _source, _options);
            _sessions.Add(source, session);
            return session;
        }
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
        }

        session.Dispose();
        return true;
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

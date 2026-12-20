namespace WinContainers.Core.Logging;

/// <summary>
/// The fakeable seam between a Log Session and the actual log feed. Implementations
/// stream new lines and serve the tail used for seeding and for polling fallback.
/// </summary>
public interface ILogStreamSource
{
    /// <summary>
    /// Streams new lines until the source ends, faults, or <paramref name="ct"/> is
    /// cancelled. When <paramref name="since"/> is set only lines produced at or after it
    /// are streamed, so reconnecting does not replay the whole history. Throws
    /// <see cref="LogSourceUnavailableException"/> when the source no longer exists.
    /// </summary>
    IAsyncEnumerable<string> StreamAsync(LogSource source, DateTimeOffset? since, CancellationToken ct);

    /// <summary>
    /// Returns the most recent <paramref name="tail"/> lines as text. Throws
    /// <see cref="LogSourceUnavailableException"/> when the source no longer exists.
    /// </summary>
    Task<string> PollAsync(LogSource source, int tail, CancellationToken ct);
}

/// <summary>
/// Raised by a <see cref="ILogStreamSource"/> when its Log Source is gone for good
/// (for example a removed container), so the session can stop retrying.
/// </summary>
public sealed class LogSourceUnavailableException(string message) : Exception(message);

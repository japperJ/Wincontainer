namespace WinContainers.Core.Logging;

/// <summary>
/// Connection state of a Log Session, in the order a session moves through them.
/// </summary>
public enum LogConnectionState
{
    /// <summary>The follow stream is attached.</summary>
    Streaming,

    /// <summary>The stream ended; retrying with exponential backoff.</summary>
    Reconnecting,

    /// <summary>Falling back to periodic polling after repeated stream failures.</summary>
    Polling,

    /// <summary>Polling also failed; the user may retry.</summary>
    Failed,

    /// <summary>No subscribers remain, so the session is detached.</summary>
    Stopped,
}

/// <summary>
/// Immutable snapshot of a session's connection state, exposed to views.
/// </summary>
public sealed record LogSessionStatus(
    LogConnectionState State,
    int Attempt = 0,
    string? Message = null,
    bool CanRetry = false,
    bool IsRemoved = false)
{
    /// <summary>The detached status.</summary>
    public static LogSessionStatus Stopped { get; } = new(LogConnectionState.Stopped);

    /// <summary>
    /// The source is gone for good (for example a removed container). The buffer keeps its
    /// final lines, but there is nothing to retry or reconnect to.
    /// </summary>
    public static LogSessionStatus Removed(string message) =>
        new(LogConnectionState.Failed, Message: message, CanRetry: false, IsRemoved: true);

    /// <summary>True while the session is still trying to read logs.</summary>
    public bool IsActive => State is LogConnectionState.Streaming
        or LogConnectionState.Reconnecting
        or LogConnectionState.Polling;
}

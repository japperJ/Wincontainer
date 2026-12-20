namespace WinContainers.Core.Logging;

/// <summary>
/// Tuning seams for a Log Session: buffer caps, seed size, polling and reconnect policy,
/// and the clock/delay used by the state machine. The defaults match the product design.
/// </summary>
public sealed class LogSessionOptions
{
    /// <summary>Lines fetched to seed a session when it first attaches.</summary>
    public int SeedTail { get; init; } = 500;

    /// <summary>Maximum retained lines (the drop marker is extra).</summary>
    public int MaxLines { get; init; } = 5000;

    /// <summary>
    /// Maximum Log Sessions the registry keeps alive. Beyond it the least recently used
    /// unsubscribed session is evicted; a subscribed session is never evicted.
    /// </summary>
    public int MaxRetainedSessions { get; init; } = 32;

    /// <summary>Maximum retained UTF-8 bytes (the drop marker is extra).</summary>
    public long MaxBytes { get; init; } = 2 * 1024 * 1024;

    /// <summary>Interval between polls once the session falls back to polling.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Exponential backoff between stream reconnects; the last entry repeats.</summary>
    public IReadOnlyList<TimeSpan> ReconnectBackoff { get; init; } =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(4),
        TimeSpan.FromSeconds(8),
        TimeSpan.FromSeconds(16),
    ];

    /// <summary>Failed stream attempts before falling back to polling.</summary>
    public int MaxStreamAttemptsBeforePolling { get; init; } = 5;

    /// <summary>Failed polls before the session reports failure with a Retry action.</summary>
    public int MaxPollFailuresBeforeFailed { get; init; } = 5;

    /// <summary>Line inserted between log runs, for example after a container restart.</summary>
    public string RestartSeparator { get; init; } = "──────── container restarted ────────";

    /// <summary>Clock used by the default delay.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// When set, replaces <see cref="TimeProvider"/>-based delays. Tests use this to make
    /// the state machine deterministic without real waits.
    /// </summary>
    public Func<TimeSpan, CancellationToken, Task>? DelayAsync { get; init; }
}

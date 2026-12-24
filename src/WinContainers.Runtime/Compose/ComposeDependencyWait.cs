namespace WinContainers.Runtime.Compose;

/// <summary>Bounds and polling cadence for Compose dependency conditions.</summary>
public sealed record ComposeDependencyWaitOptions
{
    public static readonly TimeSpan DefaultMaximumWait = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DefaultFixedGrace = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(1);

    public TimeSpan MaximumWait { get; init; } = DefaultMaximumWait;
    public TimeSpan FixedGrace { get; init; } = DefaultFixedGrace;
    public TimeSpan PollInterval { get; init; } = DefaultPollInterval;
}

/// <summary>Scheduler seam for bounded dependency waits; production uses TimeProvider-backed delay.</summary>
public interface IComposeWaitScheduler
{
    Task DelayAsync(TimeSpan delay, CancellationToken ct);
}

public sealed class TimeProviderComposeWaitScheduler(TimeProvider timeProvider) : IComposeWaitScheduler
{
    public Task DelayAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, timeProvider, ct);
}

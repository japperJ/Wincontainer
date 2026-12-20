using System.Collections.Concurrent;

namespace WinContainers.Tests.Unit.Logging;

internal static class Eventually
{
    public static async Task UntilAsync(Func<bool> condition, string because, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out after {timeoutMs} ms waiting for {because}.");
            }

            await Task.Delay(10);
        }
    }
}

/// <summary>Records the delays a Log Session asks for while completing them immediately.</summary>
internal sealed class RecordingDelay
{
    private readonly ConcurrentQueue<TimeSpan> _requested = new();

    public IReadOnlyList<TimeSpan> Requested => _requested.ToArray();

    public Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        _requested.Enqueue(delay);
        return Task.CompletedTask;
    }
}

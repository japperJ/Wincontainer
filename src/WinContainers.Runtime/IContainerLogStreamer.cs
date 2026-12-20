namespace WinContainers.Runtime;

/// <summary>
/// Starts a live, follow-mode log stream for a container. Implemented by <see cref="WslcDriver"/>
/// so WSLC execution stays in one place (ADR 0003).
/// </summary>
public interface IContainerLogStreamer
{
    Task<IContainerLogStream> StartLogStreamAsync(string id, DateTimeOffset? since, CancellationToken ct);
}

/// <summary>
/// A live container log stream that keeps producing lines until the container stops or the
/// consumer disconnects.
/// </summary>
public interface IContainerLogStream : IAsyncDisposable
{
    /// <summary>Log lines in the order the runtime produced them, without trailing line breaks.</summary>
    IAsyncEnumerable<string> Lines { get; }

    /// <summary>The process exit code once the stream has ended; null while it is running or when it could not be observed.</summary>
    int? ExitCode { get; }

    /// <summary>Standard error text collected from the stream, or null when the runtime wrote nothing.</summary>
    string? ErrorText { get; }

    /// <summary>Completes when the underlying process exits.</summary>
    Task WaitForExitAsync(CancellationToken ct);
}

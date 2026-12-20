namespace WinContainers.Core.Logging;

/// <summary>
/// Recognizes runtime messages that mean a Log Source no longer exists, so sessions can stop
/// retrying and report the removal state instead of treating the error as a transient failure.
/// </summary>
public static class LogSourceAvailability
{
    /// <summary>
    /// True when <paramref name="message"/> is a failure reported by the wslc runtime, such as
    /// <c>wslc error (1): ...</c>, rather than container log content.
    /// </summary>
    public static bool IsRuntimeFailureMessage(string? message) =>
        message is not null && message.StartsWith("wslc error (", StringComparison.Ordinal);

    /// <summary>
    /// True when <paramref name="message"/> is the runtime's report that the container is gone,
    /// such as <c>WSLC_E_CONTAINER_NOT_FOUND</c> or <c>no such container</c>.
    /// </summary>
    public static bool IsMissingContainerMessage(string? message) =>
        !string.IsNullOrWhiteSpace(message)
        && (message.Contains("WSLC_E_CONTAINER_NOT_FOUND", StringComparison.OrdinalIgnoreCase)
            || message.Contains("no such container", StringComparison.OrdinalIgnoreCase)
            || message.Contains("no longer exists", StringComparison.OrdinalIgnoreCase)
            || (message.Contains("container", StringComparison.OrdinalIgnoreCase)
                && message.Contains("not found", StringComparison.OrdinalIgnoreCase)));
}

namespace WinContainers.Core.Logging;

/// <summary>
/// The kind of feed a <see cref="LogSource"/> points at.
/// </summary>
public enum LogSourceKind
{
    /// <summary>Logs of one container, identified by its container id.</summary>
    Container,

    /// <summary>The application Output feed.</summary>
    Output,
}

/// <summary>
/// Identity of a log feed: a container id or the Output feed. Used as the key of the
/// Log Session registry and of per-source settings.
/// </summary>
public readonly record struct LogSource(LogSourceKind Kind, string Id)
{
    /// <summary>The Output feed source.</summary>
    public static LogSource Output { get; } = new(LogSourceKind.Output, string.Empty);

    /// <summary>Creates a container log source.</summary>
    public static LogSource Container(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("A container id is required.", nameof(id));
        }

        return new LogSource(LogSourceKind.Container, id);
    }

    /// <summary>Stable string key used by the registry and by persisted settings.</summary>
    public string Key => Kind == LogSourceKind.Output ? "output" : $"container:{Id}";

    /// <summary>Short human-readable name for window titles and the source picker.</summary>
    public string DisplayName => Kind == LogSourceKind.Output ? "Output" : Id;

    public override string ToString() => Key;
}

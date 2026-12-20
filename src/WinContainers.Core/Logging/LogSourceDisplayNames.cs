using System.Collections.Concurrent;

namespace WinContainers.Core.Logging;

/// <summary>
/// Remembers the friendly container name behind each container Log Source id so window titles
/// and the source picker show container names instead of raw container ids.
/// </summary>
public sealed class LogSourceDisplayNames
{
    private readonly ConcurrentDictionary<string, string> _containerNames = new(StringComparer.Ordinal);

    /// <summary>Records the display name for a container source id.</summary>
    public void Remember(string? containerId, string? containerName)
    {
        if (string.IsNullOrWhiteSpace(containerId) || string.IsNullOrWhiteSpace(containerName))
        {
            return;
        }

        _containerNames[containerId] = containerName.Trim();
    }

    /// <summary>Records the display name when <paramref name="source"/> is a container source.</summary>
    public void Remember(LogSource source, string? displayName)
    {
        if (source.Kind == LogSourceKind.Container)
        {
            Remember(source.Id, displayName);
        }
    }

    /// <summary>The remembered container name, or the source fallback when it is unknown.</summary>
    public string For(LogSource source) =>
        source.Kind == LogSourceKind.Container
        && _containerNames.TryGetValue(source.Id, out var name)
            ? name
            : source.DisplayName;
}

namespace WinContainers.Core.Logging;

/// <summary>One entry of the Log Window source picker: the source and the label shown for it.</summary>
public sealed record LogSourceChoice(LogSource Source, string DisplayName);

/// <summary>
/// Builds the entries offered by the Log Window source picker. The Output feed is always
/// available, the window's current source is always offered, and any source already known to
/// the registry is listed once. Pure and UI-free so the ordering is unit tested.
/// </summary>
public static class LogSourceChoices
{
    /// <summary>
    /// Returns the distinct choices: Output first, then container sources ordered by id.
    /// </summary>
    public static IReadOnlyList<LogSource> Build(
        LogSource current,
        IEnumerable<LogSource> known)
    {
        ArgumentNullException.ThrowIfNull(known);

        var sources = new HashSet<LogSource>(known) { LogSource.Output, current };
        return sources
            .OrderBy(source => source.Kind == LogSourceKind.Output ? 0 : 1)
            .ThenBy(source => source.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Returns the picker choices labelled with resolved display names, such as a container's
    /// name instead of its id.
    /// </summary>
    public static IReadOnlyList<LogSourceChoice> BuildChoices(
        LogSource current,
        IEnumerable<LogSource> known,
        Func<LogSource, string> displayName)
    {
        ArgumentNullException.ThrowIfNull(displayName);

        return Build(current, known)
            .Select(source => new LogSourceChoice(source, displayName(source)))
            .ToArray();
    }
}

namespace WinContainers.Core.Logging;

/// <summary>
/// Persisted size and position of a Log Window, in physical pixels. One instance is stored
/// per <see cref="LogSource"/> so reopening a source puts its window back where it was.
/// </summary>
public sealed class LogWindowGeometry
{
    public const int DefaultWidth = 900;
    public const int DefaultHeight = 600;

    public int X { get; set; }

    public int Y { get; set; }

    public int Width { get; set; } = DefaultWidth;

    public int Height { get; set; } = DefaultHeight;

    public bool IsMaximized { get; set; }

    /// <summary>True when the stored size can be used as-is.</summary>
    public bool HasValidSize => Width > 0 && Height > 0;
}

/// <summary>
/// Per-<see cref="LogSource"/> view preferences remembered across restarts. Windows are not
/// reopened on startup; only their geometry and view toggles come back when the source is
/// opened again.
/// </summary>
public sealed class LogViewPreferences
{
    public LogWindowGeometry? Geometry { get; set; }

    public bool AlwaysOnTop { get; set; }

    public bool WordWrap { get; set; } = true;

    /// <summary>Selected level filter, meaningful for the Output source.</summary>
    public string LevelFilter { get; set; } = "All";
}

/// <summary>
/// Reads and writes <see cref="LogViewPreferences"/> keyed by <see cref="LogSource.Key"/>
/// (for example <c>container:abc</c> or <c>output</c>). The backing dictionary is what
/// AppSettings persists, so this type stays UI-free and unit testable.
/// </summary>
public sealed class LogViewPreferencesStore
{
    private readonly IDictionary<string, LogViewPreferences> _entries;

    public LogViewPreferencesStore(IDictionary<string, LogViewPreferences> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _entries = entries;
    }

    /// <summary>Stored preferences for a source, or defaults when none were saved.</summary>
    public LogViewPreferences Get(LogSource source) =>
        _entries.TryGetValue(source.Key, out var preferences) ? preferences : new LogViewPreferences();

    /// <summary>The remembered geometry, or null when the source was never placed.</summary>
    public LogWindowGeometry? GetGeometry(LogSource source) =>
        _entries.TryGetValue(source.Key, out var preferences) ? preferences.Geometry : null;

    public void SaveGeometry(LogSource source, LogWindowGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);

        Update(source, preferences => preferences.Geometry = geometry);
    }

    public void SaveAlwaysOnTop(LogSource source, bool value) =>
        Update(source, preferences => preferences.AlwaysOnTop = value);

    public void SaveWordWrap(LogSource source, bool value) =>
        Update(source, preferences => preferences.WordWrap = value);

    public void SaveLevelFilter(LogSource source, string value) =>
        Update(source, preferences => preferences.LevelFilter = value ?? "All");

    private void Update(LogSource source, Action<LogViewPreferences> mutate)
    {
        if (!_entries.TryGetValue(source.Key, out var preferences))
        {
            preferences = new LogViewPreferences();
            _entries[source.Key] = preferences;
        }

        mutate(preferences);
    }
}

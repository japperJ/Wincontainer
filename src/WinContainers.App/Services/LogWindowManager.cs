using WinContainers.Core.Logging;

namespace WinContainers_App.Services;

/// <summary>
/// Owns the open Log Windows: creates one window per Log Source, focuses it when the same source
/// is popped out again, and reports when the last one closes. Closing a window only releases that
/// view's subscription; the shared Log Session stays in the registry so the in-app view can
/// re-attach to the same buffer.
/// </summary>
public sealed class LogWindowManager
{
    private readonly LogSessionRegistry _registry;
    private readonly LogWindowTracker _tracker;
    private readonly AppSettingsService _settingsService;
    private readonly IOutputService _output;
    private readonly LogSourceDisplayNames _sourceNames;
    private readonly Dictionary<LogSource, LogWindow> _windows = [];

    public LogWindowManager(
        LogSessionRegistry registry,
        LogWindowTracker tracker,
        AppSettingsService settingsService,
        IOutputService output,
        LogSourceDisplayNames sourceNames)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(sourceNames);

        _registry = registry;
        _tracker = tracker;
        _settingsService = settingsService;
        _output = output;
        _sourceNames = sourceNames;
        _tracker.LastWindowClosed += (_, _) => LastWindowClosed?.Invoke(this, EventArgs.Empty);
        _tracker.OpenChanged += (_, _) => WindowsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when the last open Log Window closes.</summary>
    public event EventHandler? LastWindowClosed;

    /// <summary>Raised when any Log Window opens or closes.</summary>
    public event EventHandler? WindowsChanged;

    /// <summary>Shared tracker of open Log Windows, also used by in-app views.</summary>
    public LogWindowTracker Tracker => _tracker;

    /// <summary>True when at least one Log Window is open.</summary>
    public bool HasOpenWindows => _tracker.HasOpenWindows;

    /// <summary>Number of open Log Windows.</summary>
    public int OpenCount => _tracker.OpenCount;

    /// <summary>Snapshot of the Log Sources that currently have an open window.</summary>
    public IReadOnlyCollection<LogSource> OpenSources => _tracker.OpenSources;

    /// <summary>Lifetime decision for closing the main window.</summary>
    public MainWindowCloseAction DecideMainWindowClose() => _tracker.DecideMainWindowClose();

    /// <summary>True when <paramref name="source"/> currently has a Log Window.</summary>
    public bool IsOpen(LogSource source) => _tracker.IsOpen(source);

    /// <summary>
    /// Opens (or focuses) the window for <paramref name="source"/>. Returns null when a window
    /// could not be registered.
    /// </summary>
    public LogWindow? Open(LogSource source)
    {
        if (_windows.TryGetValue(source, out var existing))
        {
            existing.Activate();
            return existing;
        }

        if (!_tracker.TryRegister(source))
        {
            return null;
        }

        LogWindow window;
        try
        {
            window = new LogWindow(source, _registry, this, _settingsService, _output, _sourceNames);
        }
        catch (Exception ex)
        {
            // Registration happened before creation, so release it or the tracker would keep
            // reporting an open window that does not exist.
            _tracker.Unregister(source);
            System.Diagnostics.Debug.WriteLine($"[LogWindowManager] Log Window creation failed: {ex}");
            return null;
        }

        _windows[source] = window;
        window.Activate();
        return window;
    }

    /// <summary>
    /// Moves an existing window from <paramref name="from"/> to <paramref name="to"/> without
    /// creating a new window. Returns false when <paramref name="to"/> already has a window (which
    /// is then focused) or cannot be registered, so the caller can keep the current window.
    /// </summary>
    public bool Retarget(LogWindow window, LogSource from, LogSource to)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (from == to)
        {
            return true;
        }

        if (_windows.TryGetValue(to, out var existing))
        {
            existing.Activate();
            return false;
        }

        // Register the destination first so the tracker never observes zero open windows.
        if (!_tracker.TryRegister(to))
        {
            return false;
        }

        _tracker.Unregister(from);
        _windows.Remove(from);
        _windows[to] = window;
        return true;
    }

    /// <summary>
    /// Closes the window for <paramref name="source"/> if one is open, re-attaching its content
    /// to the in-app view. Returns false when no window was open.
    /// </summary>
    public bool Close(LogSource source)
    {
        if (!_windows.TryGetValue(source, out var window))
        {
            return false;
        }

        window.Close();
        return true;
    }

    /// <summary>
    /// Called by a Log Window as it closes. The window instance is dropped (a closed WinUI window
    /// cannot be reopened) and the shared session is left untouched for the in-app view.
    /// </summary>
    public void HandleClosed(LogSource source)
    {
        _windows.Remove(source);
        _tracker.Unregister(source);
    }
}

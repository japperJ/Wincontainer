namespace WinContainers.Core.Logging;

/// <summary>What closing the main window should do given the open Log Windows.</summary>
public enum MainWindowCloseAction
{
    /// <summary>No Log Window is open, so the normal exit path applies.</summary>
    Exit,

    /// <summary>A Log Window is open, so the main window is hidden instead of closed.</summary>
    Hide,
}

/// <summary>
/// UI-independent bookkeeping for open Log Windows: which Log Sources have a window, how many,
/// and the lifetime decision that follows from them. The App owns the actual windows; this type
/// holds only the state and is therefore unit testable without WinUI.
/// </summary>
/// <remarks>
/// At most one window per Log Source is tracked. While any window is open, the main window is
/// hidden rather than closed; once the last one closes, normal exit behavior resumes. Thread-safe.
/// </remarks>
public sealed class LogWindowTracker
{
    private readonly object _gate = new();
    private readonly HashSet<LogSource> _open = [];

    /// <summary>Raised, outside the lock, when the last open Log Window closes.</summary>
    public event EventHandler? LastWindowClosed;

    /// <summary>
    /// Raised, outside the lock, whenever a window is registered or unregistered, so in-app
    /// views can show or hide their Detached indicator.
    /// </summary>
    public event EventHandler? OpenChanged;

    /// <summary>True when at least one Log Window is open.</summary>
    public bool HasOpenWindows
    {
        get
        {
            lock (_gate)
            {
                return _open.Count > 0;
            }
        }
    }

    /// <summary>Number of open Log Windows.</summary>
    public int OpenCount
    {
        get
        {
            lock (_gate)
            {
                return _open.Count;
            }
        }
    }

    /// <summary>Snapshot of the Log Sources that currently have an open window.</summary>
    public IReadOnlyCollection<LogSource> OpenSources
    {
        get
        {
            lock (_gate)
            {
                return [.. _open];
            }
        }
    }

    /// <summary>True when <paramref name="source"/> already has a window.</summary>
    public bool IsOpen(LogSource source)
    {
        lock (_gate)
        {
            return _open.Contains(source);
        }
    }

    /// <summary>
    /// Records an opened window. Returns false when the source already has one, so callers focus
    /// the existing window instead of creating a duplicate.
    /// </summary>
    public bool TryRegister(LogSource source)
    {
        bool added;
        lock (_gate)
        {
            added = _open.Add(source);
        }

        if (added)
        {
            OpenChanged?.Invoke(this, EventArgs.Empty);
        }

        return added;
    }

    /// <summary>
    /// Records a closed window. Returns false when the source had no window. Raises
    /// <see cref="LastWindowClosed"/> when this was the final one.
    /// </summary>
    public bool Unregister(LogSource source)
    {
        bool removed;
        bool last;
        lock (_gate)
        {
            removed = _open.Remove(source);
            last = removed && _open.Count == 0;
        }

        if (last)
        {
            LastWindowClosed?.Invoke(this, EventArgs.Empty);
        }

        if (removed)
        {
            OpenChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    /// <summary>Lifetime decision for closing the main window.</summary>
    public MainWindowCloseAction DecideMainWindowClose() =>
        HasOpenWindows ? MainWindowCloseAction.Hide : MainWindowCloseAction.Exit;
}

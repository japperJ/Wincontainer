using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Velopack;
using WinContainers.Core;

namespace WinContainers_App.Services;

/// <summary>
/// App-wide owner of upgrade state: the single in-flight WinContainers or WSLC upgrade
/// plus both Settings update sections' availability and status. It outlives transient
/// Settings view models so navigating away and back preserves check results, deferred
/// state, live progress, and failures. State is published through one immutable
/// <see cref="Current"/> snapshot and notifications are marshaled onto the UI dispatcher.
/// </summary>
public sealed class UpgradeStateService
{
    public const string DefaultAppUpdateStatus = "Use Check for updates to look for a newer WinContainers release.";
    public const string DefaultWslcUpdateStatus = "Use Check for updates to look for a newer WSLC release.";

    private sealed record UpdateSectionState<TPending>(
        bool IsChecking,
        bool IsAvailable,
        string Status,
        TPending? Pending)
        where TPending : class;

    private readonly object _gate = new();
    private readonly UpgradeActivity _activity = new();
    private readonly DispatcherQueue? _dispatcher;
    private UpdateSectionState<UpdateInfo> _appSection = new(false, false, DefaultAppUpdateStatus, null);
    private UpdateSectionState<WslcUpdateInfo> _wslcSection = new(false, false, DefaultWslcUpdateStatus, null);
    private UpgradeStateSnapshot _current;

    /// <summary>
    /// Creates the singleton state owner. The UI dispatcher is captured from the
    /// constructing thread and can still be resolved from <see cref="App.DispatcherQueue"/>
    /// once the app assigns it.
    /// </summary>
    public UpgradeStateService()
        : this(dispatcherQueue: null)
    {
    }

    /// <summary>Creates the state owner against an explicit UI dispatcher.</summary>
    public UpgradeStateService(DispatcherQueue? dispatcherQueue)
    {
        _dispatcher = dispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        _current = BuildSnapshotLocked();
    }

    /// <summary>Raised on the UI thread whenever upgrade state changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Raised on the UI thread when an upgrade starts, finishes, fails, or is cancelled.
    /// Percent ticks never raise this event.
    /// </summary>
    public event EventHandler<string>? AnnouncementRequested;

    /// <summary>
    /// One coherent snapshot of the active upgrade and both update sections. Read this
    /// once per UI update instead of querying individual properties.
    /// </summary>
    public UpgradeStateSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    internal bool IsCheckingAppUpdate
    {
        get
        {
            lock (_gate)
            {
                return _appSection.IsChecking;
            }
        }
        set => UpdateSection(ref _appSection, section => section with { IsChecking = value });
    }

    internal bool AppUpdateAvailable
    {
        get
        {
            lock (_gate)
            {
                return _appSection.IsAvailable;
            }
        }
        set => UpdateSection(ref _appSection, section => section with { IsAvailable = value });
    }

    internal string AppUpdateStatus
    {
        get
        {
            lock (_gate)
            {
                return _appSection.Status;
            }
        }
        set => UpdateSection(ref _appSection, section => section with { Status = value });
    }

    internal UpdateInfo? AvailableAppUpdate
    {
        get
        {
            lock (_gate)
            {
                return _appSection.Pending;
            }
        }
        set => UpdateSection(ref _appSection, section => section with { Pending = value });
    }

    internal bool IsCheckingWslcUpdate
    {
        get
        {
            lock (_gate)
            {
                return _wslcSection.IsChecking;
            }
        }
        set => UpdateSection(ref _wslcSection, section => section with { IsChecking = value });
    }

    internal bool WslcUpdateAvailable
    {
        get
        {
            lock (_gate)
            {
                return _wslcSection.IsAvailable;
            }
        }
        set => UpdateSection(ref _wslcSection, section => section with { IsAvailable = value });
    }

    internal string WslcUpdateStatus
    {
        get
        {
            lock (_gate)
            {
                return _wslcSection.Status;
            }
        }
        set => UpdateSection(ref _wslcSection, section => section with { Status = value });
    }

    internal WslcUpdateInfo? AvailableWslcUpdate
    {
        get
        {
            lock (_gate)
            {
                return _wslcSection.Pending;
            }
        }
        set => UpdateSection(ref _wslcSection, section => section with { Pending = value });
    }

    public bool TryStartWinContainersUpgrade(string version, bool portable)
    {
        string? announcement;
        lock (_gate)
        {
            if (!_activity.TryStartWinContainers(version, portable))
            {
                return false;
            }

            _appSection = _appSection with { Status = _activity.StatusText ?? _appSection.Status };
            announcement = _activity.StatusText;
            PublishSnapshotLocked();
        }

        RaiseStateChanged();
        RaiseAnnouncement(announcement);
        return true;
    }

    public void ReportWinContainersUpgradeProgress(int percent)
    {
        var changed = false;
        lock (_gate)
        {
            var previousPercent = _activity.Percent;
            if (!_activity.UpdatePercent(percent))
            {
                return;
            }

            if (_activity.Percent != previousPercent)
            {
                _appSection = _appSection with { Status = _activity.StatusText ?? _appSection.Status };
                changed = true;
                PublishSnapshotLocked();
            }
        }

        if (changed)
        {
            RaiseStateChanged();
        }
    }

    public bool TryStartWslcUpgrade(string version)
    {
        string? announcement;
        lock (_gate)
        {
            if (!_activity.TryStartWslc(version))
            {
                return false;
            }

            _wslcSection = _wslcSection with { Status = _activity.StatusText ?? _wslcSection.Status };
            announcement = _activity.StatusText;
            PublishSnapshotLocked();
        }

        RaiseStateChanged();
        RaiseAnnouncement(announcement);
        return true;
    }

    public void ClearUpgradeActivity(UpgradeOutcome outcome)
    {
        var wasActive = false;
        string? announcement = null;
        lock (_gate)
        {
            if (_activity.IsActive)
            {
                wasActive = true;
                var kind = _activity.ActiveKind;
                var terminalStatus = kind == UpgradeKind.Wslc ? _wslcSection.Status : _appSection.Status;
                announcement = string.IsNullOrWhiteSpace(terminalStatus)
                    || string.Equals(terminalStatus, _activity.StatusText, StringComparison.Ordinal)
                        ? UpgradeActivity.FinishedAnnouncement(kind, outcome)
                        : terminalStatus;

                _activity.Clear();
                PublishSnapshotLocked();
            }
        }

        if (wasActive)
        {
            RaiseStateChanged();
            RaiseAnnouncement(announcement);
        }
    }

    private void UpdateSection<T>(ref T field, Func<T, T> mutate)
    {
        lock (_gate)
        {
            var updated = mutate(field);
            if (EqualityComparer<T>.Default.Equals(field, updated))
            {
                return;
            }

            field = updated;
            PublishSnapshotLocked();
        }

        RaiseStateChanged();
    }

    private void PublishSnapshotLocked()
    {
        _current = BuildSnapshotLocked();
    }

    private UpgradeStateSnapshot BuildSnapshotLocked() => new(
        _activity.ActiveKind,
        _activity.Percent,
        _activity.StatusText,
        _activity.Tooltip,
        _activity.AccessibleName,
        _appSection.IsChecking,
        _appSection.IsAvailable,
        _appSection.Status,
        _appSection.Pending,
        _wslcSection.IsChecking,
        _wslcSection.IsAvailable,
        _wslcSection.Status,
        _wslcSection.Pending);

    private void RaiseStateChanged()
    {
        RunOnUiThread(() => StateChanged?.Invoke(this, EventArgs.Empty));
    }

    private void RaiseAnnouncement(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        RunOnUiThread(() => AnnouncementRequested?.Invoke(this, message));
    }

    private DispatcherQueue? ResolveDispatcher() => _dispatcher ?? App.DispatcherQueue;

    private void RunOnUiThread(Action action)
    {
        var dispatcher = ResolveDispatcher();
        if (dispatcher is null)
        {
            // No dispatcher exists (for example a headless host), so there is no UI
            // thread to marshal to and the notification is delivered inline.
            action();
            return;
        }

        if (dispatcher.HasThreadAccess)
        {
            action();
            return;
        }

        if (!dispatcher.TryEnqueue(() => action()))
        {
            Debug.WriteLine("[UpgradeStateService] UI dispatcher is shutting down; notification dropped.");
        }
    }
}

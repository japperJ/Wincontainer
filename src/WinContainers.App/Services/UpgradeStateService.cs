using Microsoft.UI.Dispatching;
using Velopack;
using WinContainers.Core;

namespace WinContainers_App.Services;

/// <summary>
/// App-wide owner of upgrade state: the single in-flight WinContainers or WSLC upgrade
/// plus both Settings update sections' availability and status. It outlives transient
/// Settings view models so navigating away and back preserves check results, deferred
/// state, live progress, and failures. All notifications are raised on the UI thread.
/// </summary>
public sealed class UpgradeStateService
{
    public const string DefaultAppUpdateStatus = "Use Check for updates to look for a newer WinContainers release.";
    public const string DefaultWslcUpdateStatus = "Use Check for updates to look for a newer WSLC release.";

    private readonly object _gate = new();
    private readonly UpgradeActivity _activity = new();
    private readonly DispatcherQueue? _dispatcher = DispatcherQueue.GetForCurrentThread() ?? App.DispatcherQueue;

    private bool _isCheckingAppUpdate;
    private bool _appUpdateAvailable;
    private string _appUpdateStatus = DefaultAppUpdateStatus;
    private UpdateInfo? _availableAppUpdate;

    private bool _isCheckingWslcUpdate;
    private bool _wslcUpdateAvailable;
    private string _wslcUpdateStatus = DefaultWslcUpdateStatus;
    private WslcUpdateInfo? _availableWslcUpdate;

    /// <summary>Raised on the UI thread whenever upgrade state changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Raised on the UI thread when an upgrade starts, finishes, fails, or is cancelled.
    /// Percent ticks never raise this event.
    /// </summary>
    public event EventHandler<string>? AnnouncementRequested;

    public bool IsCheckingAppUpdate
    {
        get
        {
            lock (_gate)
            {
                return _isCheckingAppUpdate;
            }
        }
        internal set
        {
            lock (_gate)
            {
                if (_isCheckingAppUpdate == value)
                {
                    return;
                }

                _isCheckingAppUpdate = value;
            }

            RaiseStateChanged();
        }
    }

    public bool AppUpdateAvailable
    {
        get
        {
            lock (_gate)
            {
                return _appUpdateAvailable;
            }
        }
        internal set
        {
            lock (_gate)
            {
                if (_appUpdateAvailable == value)
                {
                    return;
                }

                _appUpdateAvailable = value;
            }

            RaiseStateChanged();
        }
    }

    public string AppUpdateStatus
    {
        get
        {
            lock (_gate)
            {
                return _appUpdateStatus;
            }
        }
        internal set
        {
            lock (_gate)
            {
                if (string.Equals(_appUpdateStatus, value, StringComparison.Ordinal))
                {
                    return;
                }

                _appUpdateStatus = value;
            }

            RaiseStateChanged();
        }
    }

    public UpdateInfo? AvailableAppUpdate
    {
        get
        {
            lock (_gate)
            {
                return _availableAppUpdate;
            }
        }
        internal set
        {
            lock (_gate)
            {
                if (ReferenceEquals(_availableAppUpdate, value))
                {
                    return;
                }

                _availableAppUpdate = value;
            }

            RaiseStateChanged();
        }
    }

    public bool IsCheckingWslcUpdate
    {
        get
        {
            lock (_gate)
            {
                return _isCheckingWslcUpdate;
            }
        }
        internal set
        {
            lock (_gate)
            {
                if (_isCheckingWslcUpdate == value)
                {
                    return;
                }

                _isCheckingWslcUpdate = value;
            }

            RaiseStateChanged();
        }
    }

    public bool WslcUpdateAvailable
    {
        get
        {
            lock (_gate)
            {
                return _wslcUpdateAvailable;
            }
        }
        internal set
        {
            lock (_gate)
            {
                if (_wslcUpdateAvailable == value)
                {
                    return;
                }

                _wslcUpdateAvailable = value;
            }

            RaiseStateChanged();
        }
    }

    public string WslcUpdateStatus
    {
        get
        {
            lock (_gate)
            {
                return _wslcUpdateStatus;
            }
        }
        internal set
        {
            lock (_gate)
            {
                if (string.Equals(_wslcUpdateStatus, value, StringComparison.Ordinal))
                {
                    return;
                }

                _wslcUpdateStatus = value;
            }

            RaiseStateChanged();
        }
    }

    public WslcUpdateInfo? AvailableWslcUpdate
    {
        get
        {
            lock (_gate)
            {
                return _availableWslcUpdate;
            }
        }
        internal set
        {
            lock (_gate)
            {
                if (ReferenceEquals(_availableWslcUpdate, value))
                {
                    return;
                }

                _availableWslcUpdate = value;
            }

            RaiseStateChanged();
        }
    }

    public bool IsUpgradeActive
    {
        get
        {
            lock (_gate)
            {
                return _activity.IsActive;
            }
        }
    }

    public UpgradeKind ActiveUpgradeKind
    {
        get
        {
            lock (_gate)
            {
                return _activity.ActiveKind;
            }
        }
    }

    public string? ActiveUpgradeVersion
    {
        get
        {
            lock (_gate)
            {
                return _activity.Version;
            }
        }
    }

    public bool IsActiveUpgradePortable
    {
        get
        {
            lock (_gate)
            {
                return _activity.IsPortable;
            }
        }
    }

    public int? UpgradePercent
    {
        get
        {
            lock (_gate)
            {
                return _activity.Percent;
            }
        }
    }

    public bool IsUpgradeIndeterminate
    {
        get
        {
            lock (_gate)
            {
                return _activity.IsIndeterminate;
            }
        }
    }

    public string? UpgradeStatusText
    {
        get
        {
            lock (_gate)
            {
                return _activity.StatusText;
            }
        }
    }

    public string? UpgradeTooltip
    {
        get
        {
            lock (_gate)
            {
                return _activity.Tooltip;
            }
        }
    }

    public string? UpgradeAccessibleName
    {
        get
        {
            lock (_gate)
            {
                return _activity.AccessibleName;
            }
        }
    }

    /// <summary>True while either upgrade is active or either section is checking for updates.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                return _activity.IsActive || _isCheckingAppUpdate || _isCheckingWslcUpdate;
            }
        }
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

            _appUpdateStatus = _activity.StatusText ?? _appUpdateStatus;
            announcement = _activity.StatusText;
        }

        RaiseStateChanged();
        if (announcement is not null)
        {
            RaiseAnnouncement(announcement);
        }

        return true;
    }

    public bool ReportWinContainersUpgradeProgress(int percent)
    {
        var changed = false;
        lock (_gate)
        {
            var previousPercent = _activity.Percent;
            if (!_activity.UpdatePercent(percent))
            {
                return false;
            }

            if (_activity.Percent != previousPercent)
            {
                _appUpdateStatus = _activity.StatusText ?? _appUpdateStatus;
                changed = true;
            }
        }

        if (changed)
        {
            RaiseStateChanged();
        }

        return true;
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

            _wslcUpdateStatus = _activity.StatusText ?? _wslcUpdateStatus;
            announcement = _activity.StatusText;
        }

        RaiseStateChanged();
        if (announcement is not null)
        {
            RaiseAnnouncement(announcement);
        }

        return true;
    }

    public void ClearUpgradeActivity()
    {
        var wasActive = false;
        string? announcement = null;
        lock (_gate)
        {
            wasActive = _activity.IsActive;
            var activeKind = _activity.ActiveKind;
            _activity.Clear();
            if (wasActive)
            {
                announcement = activeKind == UpgradeKind.Wslc
                    ? _wslcUpdateStatus
                    : _appUpdateStatus;
                if (string.IsNullOrWhiteSpace(announcement)
                    || announcement.StartsWith("Downloading ", StringComparison.Ordinal))
                {
                    announcement = activeKind == UpgradeKind.Wslc
                        ? "WSLC update finished."
                        : "WinContainers update finished.";
                }
            }
        }

        if (wasActive)
        {
            RaiseStateChanged();
            RaiseAnnouncement(announcement!);
        }
    }

    private void RaiseStateChanged()
    {
        if (StateChanged is null)
        {
            return;
        }

        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        dispatcher.TryEnqueue(() => StateChanged?.Invoke(this, EventArgs.Empty));
    }

    private void RaiseAnnouncement(string message)
    {
        if (string.IsNullOrWhiteSpace(message) || AnnouncementRequested is null)
        {
            return;
        }

        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            AnnouncementRequested?.Invoke(this, message);
            return;
        }

        dispatcher.TryEnqueue(() => AnnouncementRequested?.Invoke(this, message));
    }
}

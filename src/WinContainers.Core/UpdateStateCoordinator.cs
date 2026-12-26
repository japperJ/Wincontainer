namespace WinContainers.Core;

/// <summary>
/// Pure state owner for both Settings update sections and the single active download/install
/// activity. It owns transitions, coherent snapshot publication, terminal announcement
/// selection, and notification ordering over an injected UI dispatch delegate. UI-free so the
/// shared-state behavior (including queued dispatch ordering) is unit tested; the App wrapper
/// supply the real WinUI dispatcher and updater payload types.
/// </summary>
public sealed class UpdateStateCoordinator<TAppUpdate, TWslcUpdate>
    where TAppUpdate : class
    where TWslcUpdate : class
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
    private readonly Action<Action> _dispatch;
    private readonly UpdateActivity _activity = new();
    private UpdateSectionState<TAppUpdate> _appSection = new(false, false, DefaultAppUpdateStatus, null);
    private UpdateSectionState<TWslcUpdate> _wslcSection = new(false, false, DefaultWslcUpdateStatus, null);
    private UpdateStateSnapshot _current;
    private bool _terminalStatusWritten;

    /// <summary>
    /// Creates the state coordinator. <paramref name="dispatch"/> receives every notification
    /// action (StateChanged before AnnouncementRequested) and defaults to inline delivery.
    /// </summary>
    public UpdateStateCoordinator(Action<Action>? dispatch = null)
    {
        _dispatch = dispatch ?? (action => action());
        _current = BuildSnapshotLocked();
    }

    /// <summary>Raised through the dispatch delegate whenever update state changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Raised through the dispatch delegate when an update starts, finishes, fails, or is
    /// cancelled. Percent ticks never raise this event.
    /// </summary>
    public event EventHandler<string>? AnnouncementRequested;

    /// <summary>One coherent snapshot of the active update and both update sections.</summary>
    public UpdateStateSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public bool IsCheckingAppUpdate
    {
        get => ReadSection(ref _appSection, section => section.IsChecking);
        set => UpdateSection(ref _appSection, section => section with { IsChecking = value });
    }

    public bool AppUpdateAvailable
    {
        get => ReadSection(ref _appSection, section => section.IsAvailable);
        set => UpdateSection(ref _appSection, section => section with { IsAvailable = value });
    }

    public string AppUpdateStatus
    {
        get => ReadSection(ref _appSection, section => section.Status);
        set => SetSectionStatus(ref _appSection, value, UpdateKind.WinContainers);
    }

    public TAppUpdate? AvailableAppUpdate
    {
        get => ReadSection(ref _appSection, section => section.Pending);
        set => UpdateSection(ref _appSection, section => section with { Pending = value });
    }

    public bool IsCheckingWslcUpdate
    {
        get => ReadSection(ref _wslcSection, section => section.IsChecking);
        set => UpdateSection(ref _wslcSection, section => section with { IsChecking = value });
    }

    public bool WslcUpdateAvailable
    {
        get => ReadSection(ref _wslcSection, section => section.IsAvailable);
        set => UpdateSection(ref _wslcSection, section => section with { IsAvailable = value });
    }

    public string WslcUpdateStatus
    {
        get => ReadSection(ref _wslcSection, section => section.Status);
        set => SetSectionStatus(ref _wslcSection, value, UpdateKind.Wslc);
    }

    public TWslcUpdate? AvailableWslcUpdate
    {
        get => ReadSection(ref _wslcSection, section => section.Pending);
        set => UpdateSection(ref _wslcSection, section => section with { Pending = value });
    }

    /// <summary>
    /// Starts a determinate WinContainers update and announces its initial status. Returns
    /// false without notifying while another update is active or the version is invalid.
    /// </summary>
    public bool TryStartWinContainersUpdate(string version, bool portable) =>
        TryStartActivity(
            () => _activity.TryStartWinContainers(version, portable),
            () => _appSection = _appSection with { Status = _activity.StatusText ?? _appSection.Status });

    /// <summary>Updates live WinContainers progress and status without raising an announcement.</summary>
    public void ReportWinContainersUpdateProgress(int percent)
    {
        lock (_gate)
        {
            var previousPercent = _activity.Percent;
            if (!_activity.UpdatePercent(percent) || _activity.Percent == previousPercent)
            {
                return;
            }

            _appSection = _appSection with { Status = _activity.StatusText ?? _appSection.Status };
            PublishSnapshotLocked();
        }

        RaiseStateChanged();
    }

    /// <summary>
    /// Starts an indeterminate WSLC update and announces its initial status. Returns false
    /// without notifying while another update is active or the version is invalid.
    /// </summary>
    public bool TryStartWslcUpdate(string version) =>
        TryStartActivity(
            () => _activity.TryStartWslc(version),
            () => _wslcSection = _wslcSection with { Status = _activity.StatusText ?? _wslcSection.Status });

    /// <summary>
    /// Clears the active update with an explicit terminal outcome and announces it. A
    /// successful or cancelled update announces the terminal Settings status written while
    /// active; failures always announce the generic outcome so raw error text is not spoken.
    /// Returns to idle without notifying when no update is active.
    /// </summary>
    public void ClearUpdateActivity(UpdateOutcome outcome)
    {
        var wasActive = false;
        string? announcement = null;
        lock (_gate)
        {
            if (_activity.IsActive)
            {
                wasActive = true;
                var kind = _activity.ActiveKind;
                var terminalStatus = kind == UpdateKind.Wslc ? _wslcSection.Status : _appSection.Status;
                var mayAnnounceStatus = outcome is UpdateOutcome.Completed or UpdateOutcome.Cancelled;
                announcement = mayAnnounceStatus
                    && _terminalStatusWritten
                    && !string.IsNullOrWhiteSpace(terminalStatus)
                        ? terminalStatus
                        : UpdateActivity.OutcomeAnnouncement(kind, outcome);

                _activity.Clear();
                _terminalStatusWritten = false;
                PublishSnapshotLocked();
            }
        }

        if (wasActive)
        {
            RaiseStateChanged();
            RaiseAnnouncement(announcement);
        }
    }

    private bool TryStartActivity(Func<bool> start, Action publishStatus)
    {
        string? announcement;
        lock (_gate)
        {
            if (!start())
            {
                return false;
            }

            publishStatus();
            _terminalStatusWritten = false;
            announcement = _activity.StatusText;
            PublishSnapshotLocked();
        }

        RaiseStateChanged();
        RaiseAnnouncement(announcement);
        return true;
    }

    private T ReadSection<TPending, T>(
        ref UpdateSectionState<TPending> section,
        Func<UpdateSectionState<TPending>, T> read)
        where TPending : class
    {
        lock (_gate)
        {
            return read(section);
        }
    }

    private void UpdateSection<TPending>(
        ref UpdateSectionState<TPending> section,
        Func<UpdateSectionState<TPending>, UpdateSectionState<TPending>> mutate)
        where TPending : class
    {
        lock (_gate)
        {
            var updated = mutate(section);
            if (EqualityComparer<UpdateSectionState<TPending>>.Default.Equals(section, updated))
            {
                return;
            }

            section = updated;
            PublishSnapshotLocked();
        }

        RaiseStateChanged();
    }

    private void SetSectionStatus<TPending>(
        ref UpdateSectionState<TPending> section,
        string value,
        UpdateKind activeKind)
        where TPending : class
    {
        lock (_gate)
        {
            if (string.Equals(section.Status, value, StringComparison.Ordinal))
            {
                return;
            }

            section = section with { Status = value };
            if (_activity.ActiveKind == activeKind)
            {
                // Any public status write while this update is active is explicit terminal
                // metadata for ClearUpdateActivity; progress ticks update the section status
                // internally and never set this flag.
                _terminalStatusWritten = true;
            }

            PublishSnapshotLocked();
        }

        RaiseStateChanged();
    }

    private void PublishSnapshotLocked() => _current = BuildSnapshotLocked();

    private UpdateStateSnapshot BuildSnapshotLocked() => new(
        _activity.ActiveKind,
        _activity.Percent,
        _activity.StatusText,
        _activity.AccessibleName,
        _appSection.IsChecking,
        _appSection.IsAvailable,
        _appSection.Status,
        _wslcSection.IsChecking,
        _wslcSection.IsAvailable,
        _wslcSection.Status);

    private void RaiseStateChanged() =>
        _dispatch(() => StateChanged?.Invoke(this, EventArgs.Empty));

    private void RaiseAnnouncement(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        _dispatch(() => AnnouncementRequested?.Invoke(this, message));
    }
}

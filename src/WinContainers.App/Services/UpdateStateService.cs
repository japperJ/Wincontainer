using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Velopack;
using WinContainers.Core;

namespace WinContainers_App.Services;

/// <summary>
/// App-wide shared state for the WinContainers self-update and WSLC runtime update. A thin
/// WinUI adapter over <see cref="UpdateStateCoordinator{TAppUpdate, TWslcUpdate}"/>: it owns the
/// Velopack payload types and marshals state/announcement notifications onto the UI thread so
/// Settings rehydrates live progress or the final status after navigation. The UI dispatcher is
/// resolved lazily from <see cref="App.DispatcherQueue"/> (never captured at construction); if
/// the queue rejects work while shutting down the notification is dropped and logged, while the
/// snapshot still carries the final state for the next read.
/// </summary>
public sealed class UpdateStateService
{
    private readonly UpdateStateCoordinator<UpdateInfo, WslcUpdateInfo> _state =
        new(RunOnUiThread);

    /// <summary>Raised on the UI thread whenever update state changes.</summary>
    public event EventHandler? StateChanged
    {
        add => _state.StateChanged += value;
        remove => _state.StateChanged -= value;
    }

    /// <summary>
    /// Raised on the UI thread when an update starts, finishes, fails, or is cancelled.
    /// Percent ticks never raise this event.
    /// </summary>
    public event EventHandler<string>? AnnouncementRequested
    {
        add => _state.AnnouncementRequested += value;
        remove => _state.AnnouncementRequested -= value;
    }

    /// <summary>
    /// One coherent snapshot of the active update and both update sections. Read this once
    /// per UI update instead of querying individual properties.
    /// </summary>
    public UpdateStateSnapshot Current => _state.Current;

    internal bool IsCheckingAppUpdate
    {
        get => _state.IsCheckingAppUpdate;
        set => _state.IsCheckingAppUpdate = value;
    }

    internal bool AppUpdateAvailable
    {
        get => _state.AppUpdateAvailable;
        set => _state.AppUpdateAvailable = value;
    }

    internal string AppUpdateStatus
    {
        get => _state.AppUpdateStatus;
        set => _state.AppUpdateStatus = value;
    }

    internal UpdateInfo? AvailableAppUpdate
    {
        get => _state.AvailableAppUpdate;
        set => _state.AvailableAppUpdate = value;
    }

    internal bool IsCheckingWslcUpdate
    {
        get => _state.IsCheckingWslcUpdate;
        set => _state.IsCheckingWslcUpdate = value;
    }

    internal bool WslcUpdateAvailable
    {
        get => _state.WslcUpdateAvailable;
        set => _state.WslcUpdateAvailable = value;
    }

    internal string WslcUpdateStatus
    {
        get => _state.WslcUpdateStatus;
        set => _state.WslcUpdateStatus = value;
    }

    internal WslcUpdateInfo? AvailableWslcUpdate
    {
        get => _state.AvailableWslcUpdate;
        set => _state.AvailableWslcUpdate = value;
    }

    public bool TryStartWinContainersUpdate(string version, bool portable) =>
        _state.TryStartWinContainersUpdate(version, portable);

    public void ReportWinContainersUpdateProgress(int percent) =>
        _state.ReportWinContainersUpdateProgress(percent);

    public bool TryStartWslcUpdate(string version) =>
        _state.TryStartWslcUpdate(version);

    public void ClearUpdateActivity(UpdateOutcome outcome) =>
        _state.ClearUpdateActivity(outcome);

    private static void RunOnUiThread(Action action)
    {
        // Resolve lazily on every notification: the singleton may be constructed before
        // App.OnLaunched publishes the UI queue, and an arbitrary constructing thread's
        // queue must never be pinned as the UI dispatcher.
        var dispatcher = App.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        if (dispatcher is null)
        {
            // No dispatcher exists (for example a headless host), so there is no UI
            // thread to marshal to and the notification is delivered inline.
            UpdateNotificationDispatch.Deliver(true, null, action);
            return;
        }

        UpdateNotificationDispatch.Deliver(
            dispatcher.HasThreadAccess,
            callback => dispatcher.TryEnqueue(() => callback()),
            action,
            () => Debug.WriteLine(
                "[UpdateStateService] UI dispatcher is shutting down; notification dropped."));
    }
}

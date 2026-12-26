using WinContainers.Core;

namespace WinContainers_App.Services;

/// <summary>
/// Pure projection of the shared <see cref="UpdateStateSnapshot"/> onto the Settings update
/// cards' status lines, progress bars, and action buttons. UI-free so the single-flight rules
/// and enablement behavior are unit tested; the page only applies these values to controls.
/// </summary>
public sealed record UpdateSettingsDisplay(
    string AppUpdateStatus,
    bool IsAppProgressVisible,
    int AppProgressValue,
    bool IsAppProgressIndeterminate,
    bool IsCheckAppUpdateEnabled,
    bool IsInstallAppUpdateEnabled,
    bool IsDeferAppUpdateEnabled,
    string WslcUpdateStatus,
    bool IsWslcProgressVisible,
    bool IsWslcProgressIndeterminate,
    bool IsCheckWslcUpdateEnabled,
    bool IsUpdateWslcEnabled)
{
    public static UpdateSettingsDisplay FromSnapshot(UpdateStateSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var isAppActive = state.IsWinContainersUpdateActive;
        var isWslcActive = state.IsWslcUpdateActive;
        var isBusy = state.IsUpdateActive;
        var canCheckApp = !state.IsCheckingAppUpdate && !isBusy;
        var canActOnAppUpdate = state.AppUpdateAvailable && canCheckApp;
        var canCheckWslc = !state.IsCheckingWslcUpdate && !isBusy;
        var canActOnWslcUpdate = state.WslcUpdateAvailable && canCheckWslc;

        return new UpdateSettingsDisplay(
            AppUpdateStatus: state.AppUpdateStatus,
            IsAppProgressVisible: isAppActive,
            AppProgressValue: isAppActive ? state.ActivePercent ?? 0 : 0,
            IsAppProgressIndeterminate: false,
            IsCheckAppUpdateEnabled: canCheckApp,
            IsInstallAppUpdateEnabled: canActOnAppUpdate,
            IsDeferAppUpdateEnabled: canActOnAppUpdate,
            WslcUpdateStatus: state.WslcUpdateStatus,
            IsWslcProgressVisible: isWslcActive,
            IsWslcProgressIndeterminate: true,
            IsCheckWslcUpdateEnabled: canCheckWslc,
            IsUpdateWslcEnabled: canActOnWslcUpdate);
    }
}

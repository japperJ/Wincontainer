using Velopack;
using WinContainers.Core;

namespace WinContainers_App.Services;

/// <summary>
/// Immutable, coherent view of the active upgrade and both Settings update sections.
/// Consumers read one snapshot so related values cannot be observed torn across a
/// concurrent progress update.
/// </summary>
public sealed record UpgradeStateSnapshot(
    UpgradeKind ActiveKind,
    int? UpgradePercent,
    string? UpgradeStatusText,
    string? UpgradeTooltip,
    string? UpgradeAccessibleName,
    bool IsCheckingAppUpdate,
    bool AppUpdateAvailable,
    string AppUpdateStatus,
    UpdateInfo? AvailableAppUpdate,
    bool IsCheckingWslcUpdate,
    bool WslcUpdateAvailable,
    string WslcUpdateStatus,
    WslcUpdateInfo? AvailableWslcUpdate)
{
    /// <summary>True while either upgrade is downloading or installing.</summary>
    public bool IsUpgradeActive => ActiveKind != UpgradeKind.None;

    /// <summary>True when the active upgrade has no percentage (the WSLC update).</summary>
    public bool IsUpgradeIndeterminate => IsUpgradeActive && UpgradePercent is null;

    /// <summary>True while the active upgrade is the WinContainers self-update.</summary>
    public bool IsWinContainersUpgradeActive => ActiveKind == UpgradeKind.WinContainers;

    /// <summary>True while the active upgrade is the WSLC runtime update.</summary>
    public bool IsWslcUpgradeActive => ActiveKind == UpgradeKind.Wslc;
}

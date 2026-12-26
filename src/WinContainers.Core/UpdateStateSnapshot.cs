namespace WinContainers.Core;

/// <summary>
/// Immutable, coherent view of the active update and both Settings update sections.
/// Consumers read one snapshot so related values cannot be observed torn across a
/// concurrent progress update. Pending update payloads stay inside the shared state
/// owner and are not part of this UI-facing snapshot.
/// </summary>
public sealed record UpdateStateSnapshot(
    UpdateKind ActiveKind,
    int? ActivePercent,
    string? ActiveTooltip,
    string? ActiveAccessibleName,
    bool IsCheckingAppUpdate,
    bool AppUpdateAvailable,
    string AppUpdateStatus,
    bool IsCheckingWslcUpdate,
    bool WslcUpdateAvailable,
    string WslcUpdateStatus)
{
    /// <summary>True while either update is downloading or installing.</summary>
    public bool IsUpdateActive => ActiveKind != UpdateKind.None;

    /// <summary>True when the active update has no percentage (the WSLC update).</summary>
    public bool IsUpdateIndeterminate => IsUpdateActive && ActivePercent is null;

    /// <summary>True while the active update is the WinContainers self-update.</summary>
    public bool IsWinContainersUpdateActive => ActiveKind == UpdateKind.WinContainers;

    /// <summary>True while the active update is the WSLC runtime update.</summary>
    public bool IsWslcUpdateActive => ActiveKind == UpdateKind.Wslc;
}

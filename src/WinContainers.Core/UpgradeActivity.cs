namespace WinContainers.Core;

/// <summary>Which upgrade an active upgrade activity represents.</summary>
public enum UpgradeKind
{
    None,
    WinContainers,
    Wslc,
}

/// <summary>
/// Pure state for the single in-flight WinContainers or WSLC upgrade, including the
/// user-visible wording derived from that state. UI-free so the single-flight rules
/// and copy are unit tested.
/// </summary>
public sealed class UpgradeActivity
{
    /// <summary>Screen-reader hint appended to the accessible name while an upgrade is active.</summary>
    public const string ActivateToOpenUpdateSettingsHint = "Activate to open update settings.";

    /// <summary>The kind of the active upgrade, or <see cref="UpgradeKind.None"/> when idle.</summary>
    public UpgradeKind ActiveKind { get; private set; } = UpgradeKind.None;

    /// <summary>True while an upgrade is downloading or installing.</summary>
    public bool IsActive => ActiveKind != UpgradeKind.None;

    /// <summary>The target version of the active upgrade.</summary>
    public string? Version { get; private set; }

    /// <summary>True when the active WinContainers upgrade targets a portable build.</summary>
    public bool IsPortable { get; private set; }

    /// <summary>Whole-number progress (0-100) for a WinContainers update, or null for WSLC.</summary>
    public int? Percent { get; private set; }

    /// <summary>True when an active upgrade has no determinate percentage (the WSLC update).</summary>
    public bool IsIndeterminate => IsActive && Percent is null;

    /// <summary>Settings status line text, or null when idle.</summary>
    public string? StatusText => ActiveKind switch
    {
        UpgradeKind.WinContainers when IsPortable =>
            $"Downloading the portable update - {Percent}%. Close WinContainers and replace the portable folder when prompted.",
        UpgradeKind.WinContainers => $"Downloading WinContainers {Version} - {Percent}%",
        UpgradeKind.Wslc => $"Downloading WSLC {Version}...",
        _ => null,
    };

    /// <summary>Title-bar indicator tooltip, identical to <see cref="StatusText"/>.</summary>
    public string? Tooltip => StatusText;

    /// <summary>Accessible name for the title-bar indicator, or null when idle.</summary>
    public string? AccessibleName => ActiveKind switch
    {
        UpgradeKind.WinContainers when IsPortable =>
            $"Downloading the portable update, {Percent} percent. Close WinContainers and replace the portable folder when prompted. {ActivateToOpenUpdateSettingsHint}",
        UpgradeKind.WinContainers =>
            $"Downloading WinContainers {Version}, {Percent} percent. {ActivateToOpenUpdateSettingsHint}",
        UpgradeKind.Wslc =>
            $"Downloading WSLC {Version}... {ActivateToOpenUpdateSettingsHint}",
        _ => null,
    };

    /// <summary>
    /// Starts a determinate WinContainers update. Returns false without changing state
    /// while another upgrade is active.
    /// </summary>
    public bool TryStartWinContainers(string version, bool portable, int initialPercent = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (IsActive)
        {
            return false;
        }

        ActiveKind = UpgradeKind.WinContainers;
        Version = version;
        IsPortable = portable;
        Percent = Math.Clamp(initialPercent, 0, 100);
        return true;
    }

    /// <summary>
    /// Starts an indeterminate WSLC update. Returns false without changing state
    /// while another upgrade is active.
    /// </summary>
    public bool TryStartWslc(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (IsActive)
        {
            return false;
        }

        ActiveKind = UpgradeKind.Wslc;
        Version = version;
        IsPortable = false;
        Percent = null;
        return true;
    }

    /// <summary>
    /// Updates the WinContainers progress, clamping to 0-100. Returns false without
    /// changing state when no determinate WinContainers update is active.
    /// </summary>
    public bool UpdatePercent(int percent)
    {
        if (ActiveKind != UpgradeKind.WinContainers)
        {
            return false;
        }

        Percent = Math.Clamp(percent, 0, 100);
        return true;
    }

    /// <summary>
    /// Returns to idle with no visible text on completion, failure, or cancellation.
    /// </summary>
    public void Clear()
    {
        ActiveKind = UpgradeKind.None;
        Version = null;
        IsPortable = false;
        Percent = null;
    }
}

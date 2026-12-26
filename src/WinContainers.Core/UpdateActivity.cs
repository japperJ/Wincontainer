namespace WinContainers.Core;

/// <summary>Which update an active download/install activity represents.</summary>
public enum UpdateKind
{
    None,
    WinContainers,
    Wslc,
}

/// <summary>
/// How the active update ended when its activity clears. <see cref="Failed"/> is zero so a
/// default <see cref="UpdateOutcome"/> never announces success.
/// </summary>
public enum UpdateOutcome
{
    Failed = 0,
    Completed = 1,
    Cancelled = 2,
}

/// <summary>
/// Pure state for the single in-flight WinContainers or WSLC update, including the
/// user-visible wording derived from that state. UI-free so the single-flight rules
/// and copy are unit tested. Update is the shared vocabulary for both the WinContainers
/// self-update and the WSLC runtime update.
/// </summary>
public sealed class UpdateActivity
{
    /// <summary>Screen-reader hint appended to the accessible name while an update is active.</summary>
    public const string ActivateToOpenUpdateSettingsHint = "Activate to open update settings.";

    private readonly record struct Presentation(string StatusText, string AccessibleName);

    /// <summary>The kind of the active update, or <see cref="UpdateKind.None"/> when idle.</summary>
    public UpdateKind ActiveKind { get; private set; } = UpdateKind.None;

    /// <summary>True while an update is downloading or installing.</summary>
    public bool IsActive => ActiveKind != UpdateKind.None;

    /// <summary>The target version of the active update.</summary>
    public string? Version { get; private set; }

    /// <summary>True when the active WinContainers update targets a portable build.</summary>
    public bool IsPortable { get; private set; }

    /// <summary>Whole-number progress (0-100) for a WinContainers update, or null for WSLC.</summary>
    public int? Percent { get; private set; }

    /// <summary>True when an active update has no determinate percentage (the WSLC update).</summary>
    public bool IsIndeterminate => IsActive && Percent is null;

    private Presentation? CurrentPresentation => ActiveKind switch
    {
        UpdateKind.WinContainers when IsPortable => new Presentation(
            $"Downloading the portable update - {Percent}%. Close WinContainers and replace the portable folder when prompted.",
            $"Downloading the portable update, {Percent} percent. Close WinContainers and replace the portable folder when prompted. {ActivateToOpenUpdateSettingsHint}"),
        UpdateKind.WinContainers => new Presentation(
            $"Downloading WinContainers {Version} - {Percent}%",
            $"Downloading WinContainers {Version}, {Percent} percent. {ActivateToOpenUpdateSettingsHint}"),
        UpdateKind.Wslc => new Presentation(
            $"Downloading WSLC {Version}...",
            $"Downloading WSLC {Version}... {ActivateToOpenUpdateSettingsHint}"),
        _ => null,
    };

    /// <summary>Settings status line text, or null when idle. Also the title-bar tooltip.</summary>
    public string? StatusText => CurrentPresentation?.StatusText;

    /// <summary>Accessible name for the title-bar indicator, or null when idle.</summary>
    public string? AccessibleName => CurrentPresentation?.AccessibleName;

    /// <summary>
    /// Generic screen-reader announcement for a terminal outcome, used when no explicit
    /// terminal status line was recorded. Mentions only the kind and outcome, never error text.
    /// </summary>
    public static string OutcomeAnnouncement(UpdateKind kind, UpdateOutcome outcome) => outcome switch
    {
        UpdateOutcome.Completed => kind == UpdateKind.Wslc
            ? "WSLC update finished."
            : "WinContainers update finished.",
        UpdateOutcome.Cancelled => kind == UpdateKind.Wslc
            ? "WSLC update cancelled."
            : "WinContainers update cancelled.",
        _ => kind == UpdateKind.Wslc
            ? "WSLC update failed."
            : "WinContainers update failed.",
    };

    /// <summary>
    /// Starts a determinate WinContainers update. Returns false without changing state
    /// while another update is active.
    /// </summary>
    public bool TryStartWinContainers(string version, bool portable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (IsActive)
        {
            return false;
        }

        ActiveKind = UpdateKind.WinContainers;
        Version = version;
        IsPortable = portable;
        Percent = 0;
        return true;
    }

    /// <summary>
    /// Starts an indeterminate WSLC update. Returns false without changing state
    /// while another update is active.
    /// </summary>
    public bool TryStartWslc(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (IsActive)
        {
            return false;
        }

        ActiveKind = UpdateKind.Wslc;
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
        if (ActiveKind != UpdateKind.WinContainers)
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
        ActiveKind = UpdateKind.None;
        Version = null;
        IsPortable = false;
        Percent = null;
    }
}

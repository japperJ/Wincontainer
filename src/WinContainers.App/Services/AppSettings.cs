using WinContainers.AI;
using WinContainers.Core.Logging;
using WinContainers.Core.Templates;

namespace WinContainers_App.Services;

public sealed class AppSettings
{
    public string? ApiToken { get; set; }

    public string? ApiPort { get; set; }

    public bool ApiLoggingEnabled { get; set; }

    public bool RemoteApiLoggingEnabled { get; set; }

    /// <summary>When false, the MCP server is disabled and /mcp returns 404.</summary>
    public bool McpEnabled { get; set; } = true;

    /// <summary>When true, MCP activity is written to the Output window.</summary>
    public bool McpLoggingEnabled { get; set; } = true;

    /// <summary>When false, non-loopback /api requests are rejected with 403.</summary>
    public bool AllowRemoteApiAccess { get; set; } = true;

    public string UpdateChannel { get; set; } = "Stable";

    public DateTimeOffset? LastUpdateCheckUtc { get; set; }

    public string? DeferredUpdateVersion { get; set; }

    /// <summary>
    /// When true, the In-App Assistant is available. Null means the setting has never
    /// been written; the effective default is off. An explicit false is never migrated.
    /// </summary>
    public bool? AiEnabled { get; set; }

    /// <summary>AI assistant provider kind, one of AiProviderKind names.</summary>
    public string AiProviderKind { get; set; } = "OpenAiCompatible";

    /// <summary>AI assistant endpoint, e.g. https://api.openai.com/v1 or http://localhost:11434/v1.</summary>
    public string AiEndpoint { get; set; } = AiProviderConfig.DefaultEndpoint;

    /// <summary>AI assistant model identifier, e.g. gpt-4o-mini or qwen2.5:3b.</summary>
    public string AiModel { get; set; } = AiProviderConfig.DefaultModel;

    /// <summary>AI API key, stored DPAPI-protected like ApiToken.</summary>
    public string? AiApiKey { get; set; }

    /// <summary>When true, destructive AI actions require explicit confirmation.</summary>
    public bool AiConfirmDestructiveActions { get; set; } = true;

    /// <summary>When true, destructive MCP actions require a confirmation round-trip before execution.</summary>
    public bool McpDestructiveConfirmationEnabled { get; set; } = true;

    /// <summary>When true, the one-time administrator-session notice has been shown.</summary>
    public bool AdministratorSessionNoticeShown { get; set; }

    /// <summary>When true, the global AI assistant panel is pinned to the right side of the app.</summary>
    public bool ShowAiPanel { get; set; }

    /// <summary>Preferred width of the AI assistant panel in pixels.</summary>
    public double AiPanelWidth { get; set; } = 380;

    /// <summary>
    /// Warn in Settings when free space on the WSLC drive drops below this many gigabytes.
    /// Zero disables the free-space warning.
    /// </summary>
    public int StorageWarnFreeSpaceGb { get; set; } = StorageUsageService.DefaultWarnFreeSpaceGb;

    /// <summary>
    /// Warn in Settings when the WSLC store grows beyond this many gigabytes.
    /// Zero disables the store-size warning.
    /// </summary>
    public int StorageWarnStoreSizeGb { get; set; } = StorageUsageService.DefaultWarnStoreSizeGb;

    /// <summary>
    /// Remembered Log Window geometry and view toggles, keyed by Log Source key
    /// (<c>container:&lt;id&gt;</c> or <c>output</c>). Windows themselves are not reopened on
    /// startup; the settings come back when a source is opened again.
    /// </summary>
    public Dictionary<string, LogViewPreferences> LogViewPreferencesBySource
    {
        get => _logViewPreferences;
        set => _logViewPreferences = value ?? [];
    }

    private Dictionary<string, LogViewPreferences> _logViewPreferences = [];

    /// <summary>
    /// Extra Template Catalog sources merged after the first-party catalog. Entries are
    /// plain URLs or folder paths, so they are stored unencrypted.
    /// </summary>
    public List<TemplateCatalogSourceSetting> TemplateCatalogSources
    {
        get => _templateCatalogSources;
        set => _templateCatalogSources = value ?? [];
    }

    private List<TemplateCatalogSourceSetting> _templateCatalogSources = [];
}

public sealed class TemplateCatalogSourceSetting
{
    public string Kind { get; set; } = "Http";

    public string Location { get; set; } = "";

    public TemplateCatalogSource ToCatalogSource() => new(
        string.Equals(Kind, "Folder", StringComparison.OrdinalIgnoreCase)
            ? TemplateCatalogSourceKind.Folder
            : TemplateCatalogSourceKind.Http,
        Location ?? string.Empty);
}

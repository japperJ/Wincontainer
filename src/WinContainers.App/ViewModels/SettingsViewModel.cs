using Velopack;
using WinContainers.AI;
using WinContainers.Core;
using WinContainers.Core.Models;
using WinContainers_App.Services;
using LogLevel = WinContainers_App.Services.LogLevel;
using System.Collections.ObjectModel;

namespace WinContainers_App.ViewModels;

public partial class SettingsViewModel : ViewModelBase
{
    private readonly IOutputService _output;
    private readonly AppSettingsService _settingsService;
    private readonly WslcUpdateService _wslcUpdateService;
    private readonly IWslcServiceClient _serviceClient;
    private readonly ChatHistoryStore _chatHistory;
    private readonly StorageUsageService _storageUsage;
    private const string UpdateCancelledStatus = "Update cancelled.";

    private readonly UpdateStateService _updateState;

    private string? _portText;
    public string? PortText
    {
        get => _portText;
        set => SetProperty(ref _portText, value);
    }

    private string? _tokenText;
    public string? TokenText
    {
        get => _tokenText;
        set => SetProperty(ref _tokenText, value);
    }

    private string? _statusText;
    public string? StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    private string? _serviceStatusText;
    public string? ServiceStatusText
    {
        get => _serviceStatusText;
        set => SetProperty(ref _serviceStatusText, value);
    }

    private bool _serviceHealthy;
    public bool ServiceHealthy
    {
        get => _serviceHealthy;
        set => SetProperty(ref _serviceHealthy, value);
    }

    private string? _versionText;
    public string? VersionText
    {
        get => _versionText;
        set => SetProperty(ref _versionText, value);
    }

    private bool _apiLoggingEnabled;
    public bool ApiLoggingEnabled
    {
        get => _apiLoggingEnabled;
        set
        {
            if (SetProperty(ref _apiLoggingEnabled, value))
            {
                _output.ApiLoggingEnabled = value;
            }
        }
    }

    private bool _remoteApiLoggingEnabled;
    public bool RemoteApiLoggingEnabled
    {
        get => _remoteApiLoggingEnabled;
        set
        {
            if (SetProperty(ref _remoteApiLoggingEnabled, value))
            {
                _output.RemoteApiLoggingEnabled = value;
            }
        }
    }

    private bool _mcpEnabled;
    public bool McpEnabled
    {
        get => _mcpEnabled;
        set
        {
            if (SetProperty(ref _mcpEnabled, value))
            {
                _output.McpEnabled = value;
                if (!_isLoading)
                {
                    _output.Write(value ? "MCP server enabled" : "MCP server disabled", LogLevel.Info);
                }
            }
        }
    }

    private bool _mcpLoggingEnabled;
    public bool McpLoggingEnabled
    {
        get => _mcpLoggingEnabled;
        set
        {
            if (SetProperty(ref _mcpLoggingEnabled, value))
            {
                _output.McpLoggingEnabled = value;
            }
        }
    }

    private bool _allowRemoteApiAccess;
    public bool AllowRemoteApiAccess
    {
        get => _allowRemoteApiAccess;
        set
        {
            if (SetProperty(ref _allowRemoteApiAccess, value))
            {
                _output.AllowRemoteApiAccess = value;
                if (!_isLoading)
                {
                    _output.Write(value ? "Remote API access enabled" : "Remote API access blocked", LogLevel.Info);
                }
            }
        }
    }

    private string _updateChannel = UpdateService.StableChannel;
    public string UpdateChannel
    {
        get => _updateChannel;
        set
        {
            if (SetProperty(ref _updateChannel, value))
            {
                var settings = _settingsService.Load();
                settings.UpdateChannel = value;
                _settingsService.Save(settings);
            }
        }
    }

    public string AppVersion => UpdateService.CurrentVersion;
    public bool IsPortable => UpdateService.IsPortable;

    /// <summary>
    /// Coherent view of the active update download/install and both update sections. Read this
    /// snapshot once per UI refresh; changes are signalled by <see cref="UpdateStateChanged"/>
    /// rather than <see cref="System.ComponentModel.INotifyPropertyChanged"/>.
    /// </summary>
    public UpdateStateSnapshot UpdateState => _updateState.Current;

    /// <summary>Raised on the UI thread whenever <see cref="UpdateState"/> changes.</summary>
    public event EventHandler? UpdateStateChanged
    {
        add => _updateState.StateChanged += value;
        remove => _updateState.StateChanged -= value;
    }

    private string _aiProviderKind = "OpenAiCompatible";
    public string AiProviderKind
    {
        get => _aiProviderKind;
        set => SetProperty(ref _aiProviderKind, value);
    }

    private bool _aiEnabled;
    /// <summary>Whether the In-App Assistant is available outside Settings.</summary>
    public bool AiEnabled
    {
        get => _aiEnabled;
        set => SetProperty(ref _aiEnabled, value);
    }

    private string _aiEndpoint = AiProviderConfig.DefaultEndpoint;
    public string AiEndpoint
    {
        get => _aiEndpoint;
        set => SetProperty(ref _aiEndpoint, value);
    }

    private string _aiModel = AiProviderConfig.DefaultModel;
    public string AiModel
    {
        get => _aiModel;
        set => SetProperty(ref _aiModel, value);
    }

    private string? _aiApiKey;
    public string? AiApiKey
    {
        get => _aiApiKey;
        set => SetProperty(ref _aiApiKey, value);
    }

    private bool _aiConfirmDestructiveActions = true;
    public bool AiConfirmDestructiveActions
    {
        get => _aiConfirmDestructiveActions;
        set => SetProperty(ref _aiConfirmDestructiveActions, value);
    }

    private bool _mcpDestructiveConfirmationEnabled = true;
    public bool McpDestructiveConfirmationEnabled
    {
        get => _mcpDestructiveConfirmationEnabled;
        set => SetProperty(ref _mcpDestructiveConfirmationEnabled, value);
    }

    private string _aiStatusText = "AI assistant settings are stored locally and never leave this machine.";
    public string AiStatusText
    {
        get => _aiStatusText;
        set => SetProperty(ref _aiStatusText, value);
    }

    public ObservableCollection<TemplateCatalogSourceSetting> TemplateSources { get; } = [];

    private string _templateSourceStatusText = "";
    public string TemplateSourceStatusText
    {
        get => _templateSourceStatusText;
        set => SetProperty(ref _templateSourceStatusText, value);
    }

    public ObservableCollection<StorageLocation> StorageLocations { get; } = [];

    private bool _isMeasuringStorage;
    public bool IsMeasuringStorage
    {
        get => _isMeasuringStorage;
        private set => SetProperty(ref _isMeasuringStorage, value);
    }

    private string _storageSummaryText = "Storage has not been measured yet.";
    public string StorageSummaryText
    {
        get => _storageSummaryText;
        private set => SetProperty(ref _storageSummaryText, value);
    }

    private string _storageDetailText = "";
    public string StorageDetailText
    {
        get => _storageDetailText;
        private set => SetProperty(ref _storageDetailText, value);
    }

    private bool _storageWarningVisible;
    public bool StorageWarningVisible
    {
        get => _storageWarningVisible;
        private set => SetProperty(ref _storageWarningVisible, value);
    }

    private string _storageWarningTitle = "";
    public string StorageWarningTitle
    {
        get => _storageWarningTitle;
        private set => SetProperty(ref _storageWarningTitle, value);
    }

    private string _storageWarningMessage = "";
    public string StorageWarningMessage
    {
        get => _storageWarningMessage;
        private set => SetProperty(ref _storageWarningMessage, value);
    }

    private double _storageWarnFreeSpaceGb = StorageUsageService.DefaultWarnFreeSpaceGb;
    public double StorageWarnFreeSpaceGb
    {
        get => _storageWarnFreeSpaceGb;
        set => SetProperty(ref _storageWarnFreeSpaceGb, value);
    }

    private double _storageWarnStoreSizeGb = StorageUsageService.DefaultWarnStoreSizeGb;
    public double StorageWarnStoreSizeGb
    {
        get => _storageWarnStoreSizeGb;
        set => SetProperty(ref _storageWarnStoreSizeGb, value);
    }

    public SettingsViewModel(IOutputService output, AppSettingsService settingsService, WslcUpdateService wslcUpdateService, IWslcServiceClient serviceClient, ChatHistoryStore chatHistory, StorageUsageService storageUsage, UpdateStateService updateStateService)
    {
        _output = output;
        _settingsService = settingsService;
        _wslcUpdateService = wslcUpdateService;
        _serviceClient = serviceClient;
        _chatHistory = chatHistory;
        _storageUsage = storageUsage;
        _updateState = updateStateService;
    }

    private bool _isLoading;
    public async Task LoadAsync()
    {
        _isLoading = true;
        try
        {
            ApiLoggingEnabled = _output.ApiLoggingEnabled;
            RemoteApiLoggingEnabled = _output.RemoteApiLoggingEnabled;
            McpEnabled = _output.McpEnabled;
            McpLoggingEnabled = _output.McpLoggingEnabled;
            AllowRemoteApiAccess = _output.AllowRemoteApiAccess;
            var settings = _settingsService.Load();
            UpdateChannel = string.Equals(settings.UpdateChannel, UpdateService.BetaChannel, StringComparison.OrdinalIgnoreCase)
                ? UpdateService.BetaChannel
                : UpdateService.StableChannel;
            PortText = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT")
                ?? settings.ApiPort
                ?? "5123";
            TokenText = ServiceEndpointResolver.ResolveToken();
            StatusText = $"Current endpoint: {_serviceClient.BaseUrl}";

            AiProviderKind = string.Equals(settings.AiProviderKind, "Ollama", StringComparison.OrdinalIgnoreCase)
                ? "Ollama"
                : "OpenAiCompatible";
            AiEnabled = AiAssistantPolicy.ResolveEnabled(
                settings.AiEnabled,
                AiChatService.ToEvidence(settings, _chatHistory));
            AiEndpoint = string.IsNullOrWhiteSpace(settings.AiEndpoint) ? AiProviderConfig.DefaultEndpoint : settings.AiEndpoint;
            AiModel = string.IsNullOrWhiteSpace(settings.AiModel) ? AiProviderConfig.DefaultModel : settings.AiModel;
            AiApiKey = settings.AiApiKey;
            AiConfirmDestructiveActions = settings.AiConfirmDestructiveActions;
            McpDestructiveConfirmationEnabled = settings.McpDestructiveConfirmationEnabled;
            StorageWarnFreeSpaceGb = settings.StorageWarnFreeSpaceGb;
            StorageWarnStoreSizeGb = settings.StorageWarnStoreSizeGb;

            TemplateSources.Clear();
            foreach (var source in settings.TemplateCatalogSources)
            {
                TemplateSources.Add(new TemplateCatalogSourceSetting
                {
                    Kind = string.Equals(source.Kind, "Folder", StringComparison.OrdinalIgnoreCase) ? "Folder" : "Http",
                    Location = source.Location,
                });
            }

            TemplateSourceStatusText = TemplateSources.Count == 0
                ? "No extra Template Catalog sources configured."
                : $"{TemplateSources.Count} extra Template Catalog source(s) configured.";

            try
            {
                ServiceHealthy = await _serviceClient.IsHealthyAsync();
                var version = await _serviceClient.GetVersionAsync();
                VersionText = ServiceHealthy ? $"WSLC version: {WslcVersionFormatter.Format(version)}" : "Service unavailable";
                ServiceStatusText = ServiceHealthy ? "WSLC service is running" : "WSLC service is not responding";
            }
            catch
            {
                ServiceHealthy = false;
                VersionText = "WSLC: unavailable";
                ServiceStatusText = "Failed to connect to WSLC service";
            }

            await RefreshStorageAsync();
        }
        finally
        {
            _isLoading = false;
        }
    }

    public void ApplyPort()
    {
        var port = string.IsNullOrWhiteSpace(PortText) ? "5123" : PortText.Trim();
        if (!int.TryParse(port, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedPort)
            || parsedPort is < 1 or > 65535)
        {
            StatusText = "Port must be a number between 1 and 65535.";
            return;
        }

        port = parsedPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PortText = port;
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", port);

        var settings = _settingsService.Load();
        settings.ApiPort = port;
        _settingsService.Save(settings);

        StatusText = $"Port saved. Restart WinContainers to apply endpoint {ServiceEndpointResolver.Resolve()}. Current endpoint: {_serviceClient.BaseUrl}";
    }

    public void ApplyToken()
    {
        var token = TokenText ?? string.Empty;
        ServiceEndpointResolver.SetToken(token);

        var settings = _settingsService.Load();
        settings.ApiToken = token;
        _settingsService.Save(settings);

        StatusText = $"Token updated and takes effect immediately. Current endpoint: {_serviceClient.BaseUrl}";
    }

    public void SaveLoggingSettings()
    {
        var settings = _settingsService.Load();
        settings.ApiLoggingEnabled = _output.ApiLoggingEnabled;
        settings.RemoteApiLoggingEnabled = _output.RemoteApiLoggingEnabled;
        settings.McpEnabled = _output.McpEnabled;
        settings.McpLoggingEnabled = _output.McpLoggingEnabled;
        settings.AllowRemoteApiAccess = _output.AllowRemoteApiAccess;
        settings.McpDestructiveConfirmationEnabled = McpDestructiveConfirmationEnabled;
        WinContainers.Service.Mcp.McpDestructiveConfirmationPolicy.SetEnabled(McpDestructiveConfirmationEnabled);
        _settingsService.Save(settings);
    }

    /// <summary>
    /// Re-reads the Enable AI assistant value after another surface (for example
    /// the destructive-action confirmation) changes it.
    /// </summary>
    public void ReloadAiEnabled()
    {
        var settings = _settingsService.Load();
        AiEnabled = AiAssistantPolicy.ResolveEnabled(
            settings.AiEnabled,
            AiChatService.ToEvidence(settings, _chatHistory));
    }

    /// <summary>
    /// Saves only the Enable AI assistant choice. Provider fields are read from disk
    /// and written back untouched, so toggling off never discards configuration.
    /// </summary>
    public void SaveAiEnabled()
    {
        var settings = _settingsService.Load();
        settings.AiEnabled = AiEnabled;
        _settingsService.Save(settings);
    }

    public void SaveAiSettings()
    {
        var settings = _settingsService.Load();
        settings.AiProviderKind = string.Equals(AiProviderKind, "Ollama", StringComparison.OrdinalIgnoreCase)
            ? "Ollama"
            : "OpenAiCompatible";
        settings.AiEndpoint = string.IsNullOrWhiteSpace(AiEndpoint) ? AiProviderConfig.DefaultEndpoint : AiEndpoint.Trim();
        settings.AiModel = string.IsNullOrWhiteSpace(AiModel) ? AiProviderConfig.DefaultModel : AiModel.Trim();
        settings.AiApiKey = AiApiKey;
        settings.AiConfirmDestructiveActions = AiConfirmDestructiveActions;
        settings.McpDestructiveConfirmationEnabled = McpDestructiveConfirmationEnabled;
        _settingsService.Save(settings);
        AiStatusText = "AI assistant settings saved.";
    }

    public void AddTemplateSource(string kind, string location)
    {
        kind = string.Equals(kind, "Folder", StringComparison.OrdinalIgnoreCase) ? "Folder" : "Http";
        location = (location ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(location))
        {
            TemplateSourceStatusText = "Enter an HTTP(S) URL or folder path.";
            return;
        }

        if (kind == "Http")
        {
            if (!Uri.TryCreate(location, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                TemplateSourceStatusText = "Enter a valid HTTP(S) URL.";
                return;
            }
        }
        else if (!Path.IsPathFullyQualified(location))
        {
            TemplateSourceStatusText = "Enter a full folder path.";
            return;
        }

        if (TemplateSources.Any(source =>
                string.Equals(source.Kind, kind, StringComparison.OrdinalIgnoreCase)
                && string.Equals(source.Location, location, StringComparison.OrdinalIgnoreCase)))
        {
            TemplateSourceStatusText = "That source is already configured.";
            return;
        }

        TemplateSources.Add(new TemplateCatalogSourceSetting { Kind = kind, Location = location });
        SaveTemplateSources();
        TemplateSourceStatusText = "Source added. Restart WinContainers to load it.";
    }

    public void RemoveTemplateSource(TemplateCatalogSourceSetting source)
    {
        if (!TemplateSources.Remove(source))
            return;

        SaveTemplateSources();
        TemplateSourceStatusText = "Source removed. Restart WinContainers to apply.";
    }

    private void SaveTemplateSources()
    {
        var settings = _settingsService.Load();
        settings.TemplateCatalogSources = [.. TemplateSources];
        _settingsService.Save(settings);
    }

    private bool TryStartWinContainersUpdate(UpdateInfo update, out string? startError)
    {
        startError = null;
        try
        {
            return _updateState.TryStartWinContainersUpdate(GetUpdateVersion(update), IsPortable);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (Exception ex)
        {
            startError = ex.Message;
            return false;
        }
    }

    private static string GetUpdateVersion(UpdateInfo update) =>
        update.TargetFullRelease.Version.ToString();

    public async Task CheckAppUpdateAsync()
    {
        _updateState.IsCheckingAppUpdate = true;
        _updateState.AppUpdateAvailable = false;
        _updateState.AvailableAppUpdate = null;
        try
        {
            var update = await UpdateService.CheckForUpdatesAsync(UpdateChannel);

            // Re-read after the network wait so an assistant opt-out (or any other
            // setting change) made during the check is not overwritten by a stale
            // snapshot.
            var latest = _settingsService.Load();
            latest.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            _settingsService.Save(latest);
            _updateState.AvailableAppUpdate = update;
            var updateVersion = update is null ? null : GetUpdateVersion(update);
            var available = updateVersion is not null && !string.Equals(
                latest.DeferredUpdateVersion, updateVersion, StringComparison.OrdinalIgnoreCase);
            _updateState.AppUpdateAvailable = available;
            _updateState.AppUpdateStatus = available
                ? $"WinContainers {updateVersion} is available."
                : $"WinContainers is up to date ({AppVersion}).";
        }
        catch (Exception ex)
        {
            var status = $"Update check failed: {ex.Message}";
            _updateState.AppUpdateStatus = status;
            _output.Write(status, LogLevel.Warning);
        }
        finally
        {
            _updateState.IsCheckingAppUpdate = false;
        }
    }

    public async Task InstallAppUpdateAsync()
    {
        var update = _updateState.AvailableAppUpdate;
        if (update is null)
        {
            return;
        }

        _updateState.IsCheckingAppUpdate = true;
        if (!TryStartWinContainersUpdate(update, out var startError))
        {
            _updateState.IsCheckingAppUpdate = false;
            if (startError is not null)
            {
                var status = $"Update install failed: {startError}";
                _updateState.AppUpdateStatus = status;
                _output.Write(status, LogLevel.Error);
            }

            return;
        }

        var outcome = UpdateOutcome.Failed;
        try
        {
            await UpdateService.DownloadAndApplyAsync(
                update,
                UpdateChannel,
                percent => _updateState.ReportWinContainersUpdateProgress(percent));
            _updateState.AppUpdateAvailable = false;
            _updateState.AvailableAppUpdate = null;
            _updateState.AppUpdateStatus = IsPortable
                ? "Portable update downloaded. Restart from the new folder to finish the update."
                : "Update downloaded. WinContainers will restart to apply it.";
            outcome = UpdateOutcome.Completed;
        }
        catch (OperationCanceledException)
        {
            outcome = UpdateOutcome.Cancelled;
            _updateState.AppUpdateStatus = UpdateCancelledStatus;
            _output.Write(_updateState.AppUpdateStatus, LogLevel.Info);
        }
        catch (Exception ex)
        {
            outcome = UpdateOutcome.Failed;
            var status = $"Update install failed: {ex.Message}";
            _updateState.AppUpdateStatus = status;
            _output.Write(status, LogLevel.Error);
        }
        finally
        {
            _updateState.ClearUpdateActivity(outcome);
            _updateState.IsCheckingAppUpdate = false;
        }
    }

    public void DeferAppUpdate()
    {
        var update = _updateState.AvailableAppUpdate;
        if (update is null)
        {
            return;
        }

        var settings = _settingsService.Load();
        settings.DeferredUpdateVersion = GetUpdateVersion(update);
        _settingsService.Save(settings);
        _updateState.AppUpdateAvailable = false;
        _updateState.AppUpdateStatus = "Update deferred. Use Check for updates to review it again.";
    }

    public async Task CheckWslcUpdateAsync()
    {
        _updateState.IsCheckingWslcUpdate = true;
        _updateState.WslcUpdateAvailable = false;
        _updateState.AvailableWslcUpdate = null;
        try
        {
            var installedVersion = await _serviceClient.GetVersionAsync();
            var update = await _wslcUpdateService.CheckForUpdateAsync(installedVersion);
            _updateState.AvailableWslcUpdate = update;
            var available = update is not null;
            _updateState.WslcUpdateAvailable = available;
            _updateState.WslcUpdateStatus = available
                ? $"WSLC {update!.Version} is available."
                : $"WSLC is up to date ({WslcVersionFormatter.Format(installedVersion)}).";
        }
        catch (Exception ex)
        {
            var status = $"Update check failed: {ex.Message}";
            _updateState.WslcUpdateStatus = status;
            _output.Write(status, LogLevel.Warning);
        }
        finally
        {
            _updateState.IsCheckingWslcUpdate = false;
        }
    }

    public async Task UpdateWslcAsync()
    {
        var update = _updateState.AvailableWslcUpdate;
        if (update is null)
        {
            return;
        }

        _updateState.IsCheckingWslcUpdate = true;
        if (!TryStartWslcUpdate(update.Version, out var startError))
        {
            _updateState.IsCheckingWslcUpdate = false;
            if (startError is not null)
            {
                var status = $"WSLC update failed: {startError}";
                _updateState.WslcUpdateStatus = status;
                _output.Write(status, LogLevel.Error);
            }

            return;
        }

        var outcome = UpdateOutcome.Failed;
        try
        {
            await _wslcUpdateService.InstallAsync(update);
            _updateState.WslcUpdateStatus = "WSLC updated. Restart Windows if wslc is not available yet.";
            _updateState.WslcUpdateAvailable = false;
            _updateState.AvailableWslcUpdate = null;
            outcome = UpdateOutcome.Completed;
        }
        catch (OperationCanceledException)
        {
            outcome = UpdateOutcome.Cancelled;
            _updateState.WslcUpdateStatus = "Update cancelled.";
            _output.Write(_updateState.WslcUpdateStatus, LogLevel.Info);
        }
        catch (Exception ex)
        {
            outcome = UpdateOutcome.Failed;
            var status = $"WSLC update failed: {ex.Message}";
            _updateState.WslcUpdateStatus = status;
            _output.Write(status, LogLevel.Error);
        }
        finally
        {
            _updateState.ClearUpdateActivity(outcome);
        }

        try
        {
            if (outcome == UpdateOutcome.Completed)
            {
                await LoadAsync();
            }
        }
        catch (Exception ex)
        {
            _output.Write($"WSLC update refresh failed: {ex.Message}", LogLevel.Warning);
        }
        finally
        {
            _updateState.IsCheckingWslcUpdate = false;
        }
    }

    private bool TryStartWslcUpdate(string version, out string? startError)
    {
        startError = null;
        try
        {
            return _updateState.TryStartWslcUpdate(version);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (Exception ex)
        {
            startError = ex.Message;
            return false;
        }
    }

    public async Task RefreshStorageAsync()
    {
        if (IsMeasuringStorage)
        {
            return;
        }

        IsMeasuringStorage = true;
        try
        {
            var settings = _settingsService.Load();
            var report = await _storageUsage.MeasureAsync(
                settings.StorageWarnFreeSpaceGb,
                settings.StorageWarnStoreSizeGb,
                CancellationToken.None);
            ApplyStorageReport(report);
        }
        catch (Exception ex)
        {
            StorageSummaryText = "WSLC storage could not be measured.";
            StorageDetailText = ex.Message;
            StorageWarningTitle = "WSLC storage";
            StorageWarningMessage = $"Storage could not be measured: {ex.Message}";
            StorageWarningVisible = true;
        }
        finally
        {
            IsMeasuringStorage = false;
        }
    }

    public void ApplyStorageThresholds()
    {
        var settings = _settingsService.Load();
        settings.StorageWarnFreeSpaceGb = ToThresholdGb(StorageWarnFreeSpaceGb);
        settings.StorageWarnStoreSizeGb = ToThresholdGb(StorageWarnStoreSizeGb);
        _settingsService.Save(settings);
        StorageWarnFreeSpaceGb = settings.StorageWarnFreeSpaceGb;
        StorageWarnStoreSizeGb = settings.StorageWarnStoreSizeGb;
    }

    private static int ToThresholdGb(double value)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            return 0;
        }

        return (int)Math.Min(int.MaxValue, Math.Round(value));
    }

    private void ApplyStorageReport(StorageUsageReport report)
    {
        StorageSummaryText = report.StoreMeasured
            ? $"WSLC store: {report.StoreText}"
            : "WSLC store: not found";

        var detailParts = new List<string> { report.DriveText };
        if (report.DriveRoot is not null)
        {
            detailParts.Add($"Drive {report.DriveRoot}");
        }

        if (report.WarnFreeBytes > 0)
        {
            detailParts.Add($"warn below {StorageSizeFormatter.Format(report.WarnFreeBytes)} free");
        }

        if (report.WarnStoreBytes > 0)
        {
            detailParts.Add($"warn above {StorageSizeFormatter.Format(report.WarnStoreBytes)} store");
        }

        StorageDetailText = string.Join(" · ", detailParts);

        StorageLocations.Clear();
        foreach (var location in report.Locations)
        {
            StorageLocations.Add(location);
        }

        StorageWarningTitle = report.WarningTitle;
        StorageWarningMessage = report.WarningMessage;
        StorageWarningVisible = report.HasWarning;
    }
}

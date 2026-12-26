using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.UI;
using WinContainers_App.Services;
using WinContainers_App.ViewModels;

namespace WinContainers_App.Pages;

public sealed partial class SettingsPage : Page
{
    public const string ScrollToUpdatesParameter = "scrollToUpdates";

    private readonly SettingsViewModel _viewModel;
    private bool _isLoading;
    private bool _isSyncingAiState;
    private bool _scrollToUpdatesOnLoad;

    public SettingsPage()
    {
        InitializeComponent();

        _viewModel = ViewModelLocator.SettingsViewModel;
        Loaded += SettingsPage_Loaded;
        Unloaded += SettingsPage_Unloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _scrollToUpdatesOnLoad = string.Equals(e.Parameter as string, ScrollToUpdatesParameter, StringComparison.Ordinal);
    }

    public void ScrollToUpdates()
    {
        if (!IsLoaded || _isLoading)
        {
            _scrollToUpdatesOnLoad = true;
            return;
        }

        UpdateLayout();
        UpdatesCard.StartBringIntoView();
    }

    internal void RefreshAiState()
    {
        _viewModel.ReloadAiEnabled();
        _isSyncingAiState = true;
        try
        {
            AiEnabledToggle.IsOn = _viewModel.AiEnabled;
            UpdateAiConfigVisibility();
        }
        finally
        {
            _isSyncingAiState = false;
        }
    }

    private async void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _viewModel.UpdateStateChanged -= SettingsPage_UpdateStateChanged;
        _viewModel.UpdateStateChanged += SettingsPage_UpdateStateChanged;
        UpdateUpdatesDisplay();
        _isLoading = true;
        try
        {
            await _viewModel.LoadAsync();
            if (!IsLoaded)
            {
                return;
            }

            PortBox.Text = _viewModel.PortText;
            TokenBox.Text = _viewModel.TokenText;
            ApiLoggingToggle.IsOn = _viewModel.ApiLoggingEnabled;
            RemoteApiLoggingToggle.IsOn = _viewModel.RemoteApiLoggingEnabled;
            AllowRemoteApiToggle.IsOn = _viewModel.AllowRemoteApiAccess;
            McpEnabledToggle.IsOn = _viewModel.McpEnabled;
            McpLoggingToggle.IsOn = _viewModel.McpLoggingEnabled;
            McpDestructiveConfirmationToggle.IsOn = _viewModel.McpDestructiveConfirmationEnabled;
            AppVersionText.Text = _viewModel.AppVersion;
            UpdateChannelBox.SelectedValue = _viewModel.UpdateChannel;
            AiProviderBox.SelectedValue = _viewModel.AiProviderKind;
            AiEnabledToggle.IsOn = _viewModel.AiEnabled;
            UpdateAiConfigVisibility();
            AiEndpointBox.Text = _viewModel.AiEndpoint;
            AiModelBox.Text = _viewModel.AiModel;
            AiKeyBox.Password = _viewModel.AiApiKey ?? string.Empty;
            AiConfirmToggle.IsOn = _viewModel.AiConfirmDestructiveActions;
            AiStatusText.Text = _viewModel.AiStatusText;
            TemplateSourcesList.ItemsSource = _viewModel.TemplateSources;
            TemplateSourceStatusText.Text = _viewModel.TemplateSourceStatusText;
            StorageLocationsList.ItemsSource = _viewModel.StorageLocations;
            StorageFreeWarnBox.Value = _viewModel.StorageWarnFreeSpaceGb;
            StorageStoreWarnBox.Value = _viewModel.StorageWarnStoreSizeGb;
            UpdateStorageDisplay();
            UpdateStatusDisplay();
        }
        finally
        {
            _isLoading = false;
        }

        if (_scrollToUpdatesOnLoad && IsLoaded)
        {
            _scrollToUpdatesOnLoad = false;
            ScrollToUpdates();
        }
    }

    private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.UpdateStateChanged -= SettingsPage_UpdateStateChanged;
    }

    private void SettingsPage_UpdateStateChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        UpdateUpdatesDisplay();
    }

    private void UpdateStatusDisplay()
    {
        EndpointText.Text = _viewModel.StatusText;
        ServiceStatusText.Text = _viewModel.ServiceStatusText;
        ServiceDot.Fill = new SolidColorBrush(_viewModel.ServiceHealthy
            ? Color.FromArgb(255, 0, 200, 83)
            : Color.FromArgb(255, 255, 179, 0));
        VersionText.Text = _viewModel.VersionText;
        UpdateUpdatesDisplay();
    }

    private void UpdateUpdatesDisplay()
    {
        var display = UpdateSettingsDisplay.FromSnapshot(_viewModel.UpdateState);

        AppUpdateStatusText.Text = display.AppUpdateStatus;
        AppUpdateProgressBar.IsIndeterminate = display.IsAppProgressIndeterminate;
        AppUpdateProgressBar.Value = display.AppProgressValue;
        AppUpdateProgressBar.Visibility = display.IsAppProgressVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        CheckAppUpdateButton.IsEnabled = display.IsCheckAppUpdateEnabled;
        InstallAppUpdateButton.IsEnabled = display.IsInstallAppUpdateEnabled;
        DeferAppUpdateButton.IsEnabled = display.IsDeferAppUpdateEnabled;
        WslcUpdateStatusText.Text = display.WslcUpdateStatus;
        WslcUpdateProgressBar.IsIndeterminate = display.IsWslcProgressIndeterminate;
        WslcUpdateProgressBar.Visibility = display.IsWslcProgressVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        CheckWslcUpdateButton.IsEnabled = display.IsCheckWslcUpdateEnabled;
        UpdateWslcButton.IsEnabled = display.IsUpdateWslcEnabled;
    }

    private void UpdateStorageDisplay()
    {
        StorageSummaryText.Text = _viewModel.StorageSummaryText;
        StorageDetailText.Text = _viewModel.StorageDetailText;
        StorageWarningBar.Title = _viewModel.StorageWarningTitle;
        StorageWarningBar.Message = _viewModel.StorageWarningMessage;
        StorageWarningBar.IsOpen = _viewModel.StorageWarningVisible;
        RefreshStorageButton.IsEnabled = !_viewModel.IsMeasuringStorage;
    }

    private async void RefreshStorageButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshStorageButton.IsEnabled = false;
        await _viewModel.RefreshStorageAsync();
        if (!IsLoaded) return;
        UpdateStorageDisplay();
    }

    private async void ApplyStorageThresholdsButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.StorageWarnFreeSpaceGb = StorageFreeWarnBox.Value;
        _viewModel.StorageWarnStoreSizeGb = StorageStoreWarnBox.Value;
        _viewModel.ApplyStorageThresholds();
        StorageFreeWarnBox.Value = _viewModel.StorageWarnFreeSpaceGb;
        StorageStoreWarnBox.Value = _viewModel.StorageWarnStoreSizeGb;
        await _viewModel.RefreshStorageAsync();
        if (!IsLoaded) return;
        UpdateStorageDisplay();
    }

    private void ApplyPortButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.PortText = PortBox.Text;
        _viewModel.ApplyPort();
        UpdateStatusDisplay();
    }

    private void ApplyTokenButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.TokenText = TokenBox.Text;
        _viewModel.ApplyToken();
        UpdateStatusDisplay();
    }

    private void ApiLoggingToggle_Toggled(object sender, RoutedEventArgs e)
    {
        _viewModel.ApiLoggingEnabled = ApiLoggingToggle.IsOn;
        _viewModel.SaveLoggingSettings();
    }

    private void RemoteApiLoggingToggle_Toggled(object sender, RoutedEventArgs e)
    {
        _viewModel.RemoteApiLoggingEnabled = RemoteApiLoggingToggle.IsOn;
        _viewModel.SaveLoggingSettings();
    }

    private void AllowRemoteApiToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _viewModel.AllowRemoteApiAccess = AllowRemoteApiToggle.IsOn;
        _viewModel.SaveLoggingSettings();
    }

    private void McpEnabledToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _viewModel.McpEnabled = McpEnabledToggle.IsOn;
        _viewModel.SaveLoggingSettings();
    }

    private void McpLoggingToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _viewModel.McpLoggingEnabled = McpLoggingToggle.IsOn;
        _viewModel.SaveLoggingSettings();
    }

    private void McpDestructiveConfirmationToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _viewModel.McpDestructiveConfirmationEnabled = McpDestructiveConfirmationToggle.IsOn;
        _viewModel.SaveLoggingSettings();
    }

    private void AiEnabledToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _isSyncingAiState) return;
        _viewModel.AiEnabled = AiEnabledToggle.IsOn;
        _viewModel.SaveAiEnabled();
        UpdateAiConfigVisibility();
    }

    private void UpdateAiConfigVisibility()
    {
        AiConfigPanel.Visibility = _viewModel.AiEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CheckWslcUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        CheckWslcUpdateButton.IsEnabled = false;
        await _viewModel.CheckWslcUpdateAsync();
        if (!IsLoaded) return;
        UpdateStatusDisplay();
    }

    private async void CheckAppUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.CheckAppUpdateAsync();
        if (!IsLoaded) return;
        UpdateStatusDisplay();
    }

    private async void InstallAppUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.InstallAppUpdateAsync();
        if (!IsLoaded) return;
        UpdateStatusDisplay();
    }

    private void DeferAppUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.DeferAppUpdate();
        UpdateStatusDisplay();
    }

    private void UpdateChannelBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UpdateChannelBox.SelectedValue is string channel)
        {
            _viewModel.UpdateChannel = channel;
        }
    }

    private async void UpdateWslcButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Update WSLC",
            Content = "Updating WSLC runs an elevated installer and will request administrator approval. Continue?",
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        if (!IsLoaded) return;
        CheckWslcUpdateButton.IsEnabled = false;
        UpdateWslcButton.IsEnabled = false;
        await _viewModel.UpdateWslcAsync();
        if (!IsLoaded) return;
        UpdateStatusDisplay();
    }

    private void SaveAiSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.AiProviderKind = (AiProviderBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "OpenAiCompatible";
        _viewModel.AiEndpoint = AiEndpointBox.Text;
        _viewModel.AiModel = AiModelBox.Text;
        _viewModel.AiApiKey = string.IsNullOrWhiteSpace(AiKeyBox.Password) ? null : AiKeyBox.Password;
        _viewModel.AiConfirmDestructiveActions = AiConfirmToggle.IsOn;
        _viewModel.SaveAiSettings();
        AiStatusText.Text = _viewModel.AiStatusText;
    }

    private void AddTemplateSourceButton_Click(object sender, RoutedEventArgs e)
    {
        var kind = (TemplateSourceKindBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Http";
        _viewModel.AddTemplateSource(kind, TemplateSourceLocationBox.Text);
        if (_viewModel.TemplateSourceStatusText.StartsWith("Source added", StringComparison.Ordinal))
        {
            TemplateSourceLocationBox.Text = string.Empty;
        }

        TemplateSourceStatusText.Text = _viewModel.TemplateSourceStatusText;
    }

    private void RemoveTemplateSourceButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TemplateCatalogSourceSetting source)
        {
            _viewModel.RemoveTemplateSource(source);
            TemplateSourceStatusText.Text = _viewModel.TemplateSourceStatusText;
        }
    }
}

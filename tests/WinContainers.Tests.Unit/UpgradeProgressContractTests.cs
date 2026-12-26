using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class UpgradeProgressContractTests
{
    [Fact]
    public void UpdateService_DownloadAndApplyAsync_ShouldForwardIntegerProgressCallback()
    {
        var source = AppSource.Read("UpdateService.cs");
        var download = TestSource.ExtractMethod(source, "DownloadAndApplyAsync");

        Regex.IsMatch(download, @"Action<int>\?\s+progress\s*=\s*null")
            .Should().BeTrue("the download path accepts a Velopack-style 0-100 percent callback");
        download.Should().Contain("await updateManager.DownloadUpdatesAsync(update, progress);");
        download.Should().Contain("IsMissingAssetFailure(ex)");
        download.Should().Contain("UpdatePackageMissingException");
        download.Should().Contain("WaitExitThenApplyUpdates(update);");

        var downloadIndex = download.IndexOf("DownloadUpdatesAsync(update, progress)", StringComparison.Ordinal);
        var applyIndex = download.IndexOf("WaitExitThenApplyUpdates(update);", StringComparison.Ordinal);
        downloadIndex.Should().BeGreaterThanOrEqualTo(0);
        applyIndex.Should().BeGreaterThan(downloadIndex);
    }

    [Fact]
    public void SettingsViewModel_InstallAppUpdateAsync_ShouldForwardProgressIntoSharedUpgradeState()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var install = TestSource.ExtractMethod(source, "InstallAppUpdateAsync");

        Regex.IsMatch(
                install,
                @"await UpdateService\.DownloadAndApplyAsync\(\s*update,\s*UpdateChannel,\s*percent\s*=>\s*_upgradeState\.ReportWinContainersUpgradeProgress\(percent\)\s*\)",
                RegexOptions.Singleline)
            .Should().BeTrue("the update service percent callback must feed the shared upgrade state");
    }

    [Fact]
    public void SettingsViewModel_InstallAppUpdateAsync_ShouldKeepCompletionFailureAndLogWordingAndClearActiveState()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var install = TestSource.ExtractMethod(source, "InstallAppUpdateAsync");

        install.Should().Contain("Portable update downloaded. Restart from the new folder to finish the update.");
        install.Should().Contain("Update downloaded. WinContainers will restart to apply it.");
        install.Should().Contain("Update install failed: {ex.Message}");
        install.Should().Contain("_output.Write(status, LogLevel.Error);");
        install.Should().Contain("outcome = UpgradeOutcome.Completed;");
        var finallyIndex = install.IndexOf("finally", StringComparison.Ordinal);
        finallyIndex.Should().BeGreaterThan(0);
        var finallyBlock = TestSource.ExtractBlockAfter(install, "finally");
        finallyBlock.Should().Contain("_upgradeState.ClearUpgradeActivity(outcome);");
        finallyBlock.Should().Contain("_upgradeState.IsCheckingAppUpdate = false;");
    }

    [Fact]
    public void UpgradeStateService_ShouldPublishLiveWinContainersStatusFromProgressCallbacks()
    {
        var source = AppSource.Read("Services/UpgradeStateService.cs");
        var report = TestSource.ExtractMethod(source, "ReportWinContainersUpgradeProgress");

        report.Should().Contain("public void ReportWinContainersUpgradeProgress(int percent)");
        report.Should().Contain("_activity.UpdatePercent(percent)");
        report.Should().Contain("_appSection = _appSection with { Status = _activity.StatusText ?? _appSection.Status };");
        report.Should().Contain("PublishSnapshotLocked();");
        report.Should().Contain("RaiseStateChanged();");
    }

    [Fact]
    public void SettingsViewModel_ShouldExposeLiveUpgradeStateSnapshotForSettingsPage()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");

        source.Should().Contain("public UpgradeStateSnapshot UpgradeState => _upgradeState.Current;");
        source.Should().Contain("public event EventHandler? UpgradeStateChanged");
        source.Should().Contain("add => _upgradeState.StateChanged += value;");
        source.Should().Contain("remove => _upgradeState.StateChanged -= value;");
        source.Should().NotContain("public bool IsWinContainersUpgradeActive =>");
        source.Should().NotContain("public bool IsWslcUpgradeActive =>");
        source.Should().NotContain("public int? UpgradePercent =>");
    }

    [Fact]
    public void SettingsPageXaml_ShouldContainDeterminateWinContainersProgressBar()
    {
        var xaml = AppSource.Read("Pages/SettingsPage.xaml");
        var statusIndex = xaml.IndexOf("x:Name=\"AppUpdateStatusText\"", StringComparison.Ordinal);
        var progressIndex = xaml.IndexOf("x:Name=\"AppUpdateProgressBar\"", StringComparison.Ordinal);
        var buttonsIndex = xaml.IndexOf("x:Name=\"CheckAppUpdateButton\"", StringComparison.Ordinal);

        statusIndex.Should().BeGreaterThanOrEqualTo(0);
        progressIndex.Should().BeGreaterThan(statusIndex, "progress sits under the WinContainers status line");
        buttonsIndex.Should().BeGreaterThan(progressIndex, "progress sits above the WinContainers update actions");

        var progressBar = TestSource.ExtractXamlElement(xaml, "AppUpdateProgressBar");
        progressBar.Should().Contain("Minimum=\"0\"");
        progressBar.Should().Contain("Maximum=\"100\"");
        progressBar.Should().Contain("IsIndeterminate=\"False\"");
        progressBar.Should().Contain("Visibility=\"Collapsed\"");
        progressBar.Should().Contain("AutomationProperties.Name=\"WinContainers update download progress\"");
        progressBar.Should().Contain("AutomationProperties.AutomationId=\"AppUpdateProgressBar\"");
    }

    [Fact]
    public void SettingsPageXaml_ShouldNotAddCancelControlToUpgradeCards()
    {
        var xaml = AppSource.Read("Pages/SettingsPage.xaml");
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");

        xaml.Should().NotContain("Content=\"Cancel\"");
        xaml.Should().NotContain("CancelAppUpdate");
        xaml.Should().NotContain("CancelWslcUpdate");
        codeBehind.Should().NotContain("CancelAppUpdate");
        codeBehind.Should().NotContain("CancelWslcUpdate");
    }

    [Fact]
    public void SettingsPage_ShouldSubscribeToUpgradeStateAndUpdateProgressLive()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");

        codeBehind.Should().Contain("Unloaded += SettingsPage_Unloaded;");
        codeBehind.Should().Contain("_viewModel.UpgradeStateChanged += SettingsPage_UpgradeStateChanged;");

        var unloaded = TestSource.ExtractMethod(codeBehind, "SettingsPage_Unloaded");
        unloaded.Should().Contain("_viewModel.UpgradeStateChanged -= SettingsPage_UpgradeStateChanged;");

        var changed = TestSource.ExtractMethod(codeBehind, "SettingsPage_UpgradeStateChanged");
        changed.Should().Contain("if (!IsLoaded)");
        changed.Should().Contain("UpdateUpdatesDisplay();");

        var loaded = TestSource.ExtractMethod(codeBehind, "SettingsPage_Loaded");
        var unsubscribeIndex = loaded.IndexOf("_viewModel.UpgradeStateChanged -= SettingsPage_UpgradeStateChanged;", StringComparison.Ordinal);
        var subscribeIndex = loaded.IndexOf("_viewModel.UpgradeStateChanged += SettingsPage_UpgradeStateChanged;", StringComparison.Ordinal);
        var immediateIndex = loaded.IndexOf("UpdateUpdatesDisplay();", StringComparison.Ordinal);
        var loadIndex = loaded.IndexOf("await _viewModel.LoadAsync();", StringComparison.Ordinal);
        var rehydrateIndex = loaded.IndexOf("UpdateStatusDisplay();", StringComparison.Ordinal);
        unsubscribeIndex.Should().BeGreaterThanOrEqualTo(0, "repeated Loaded events must not double-subscribe");
        subscribeIndex.Should().BeGreaterThan(unsubscribeIndex);
        immediateIndex.Should().BeGreaterThan(subscribeIndex, "revisiting Settings shows live state immediately");
        loadIndex.Should().BeGreaterThan(immediateIndex);
        rehydrateIndex.Should().BeGreaterThan(loadIndex, "Settings rehydrates the final update status after loading");
    }

    [Fact]
    public void SettingsPage_Loaded_ShouldStopUpdatingControlsWhenUnloadedDuringLoad()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var loaded = TestSource.ExtractMethod(codeBehind, "SettingsPage_Loaded");

        var loadIndex = loaded.IndexOf("await _viewModel.LoadAsync();", StringComparison.Ordinal);
        var guardIndex = loaded.IndexOf("if (!IsLoaded)", StringComparison.Ordinal);
        var firstControlIndex = loaded.IndexOf("PortBox.Text = _viewModel.PortText;", StringComparison.Ordinal);
        var statusIndex = loaded.IndexOf("UpdateStatusDisplay();", StringComparison.Ordinal);
        var scrollIndex = loaded.IndexOf("ScrollToUpdates();", StringComparison.Ordinal);
        var finalizeIndex = loaded.IndexOf("_isLoading = false;", StringComparison.Ordinal);

        loadIndex.Should().BeGreaterThanOrEqualTo(0);
        guardIndex.Should().BeGreaterThan(loadIndex);
        firstControlIndex.Should().BeGreaterThan(guardIndex, "an unloaded page must not update controls after the await");
        statusIndex.Should().BeGreaterThan(firstControlIndex);
        finalizeIndex.Should().BeGreaterThan(statusIndex);
        scrollIndex.Should().BeGreaterThan(statusIndex, "the update card is scrolled after the page finishes loading");
    }

    [Fact]
    public void SettingsPage_UpdateStatusDisplay_ShouldRefreshUpdatesThroughSharedDisplayHelper()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var status = TestSource.ExtractMethod(codeBehind, "UpdateStatusDisplay");

        status.Should().Contain("EndpointText.Text = _viewModel.StatusText;");
        status.Should().Contain("UpdateUpdatesDisplay();");
    }

    [Fact]
    public void SettingsPage_UpdateUpdatesDisplay_ShouldDriveProgressAndDisableBothSectionsFromOneSnapshot()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var update = TestSource.ExtractMethod(codeBehind, "UpdateUpdatesDisplay");

        update.Should().Contain("var state = _viewModel.UpgradeState;");
        Regex.Matches(update, @"_viewModel\.UpgradeState\b").Count
            .Should().Be(1, "the UI must read one coherent snapshot instead of repeated torn queries");
        update.Should().Contain("AppUpdateStatusText.Text = state.AppUpdateStatus;");
        update.Should().Contain("WslcUpdateStatusText.Text = state.WslcUpdateStatus;");
        update.Should().Contain("AppUpdateProgressBar.IsIndeterminate = false;");

        Regex.IsMatch(
                update,
                @"AppUpdateProgressBar\.Value\s*=\s*state\.IsWinContainersUpgradeActive\s*\?\s*state\.UpgradePercent\s*\?\?\s*0\s*:\s*0;")
            .Should().BeTrue("the progress bar shows the live percent while the WinContainers update is active");
        Regex.IsMatch(
                update,
                @"AppUpdateProgressBar\.Visibility\s*=\s*state\.IsWinContainersUpgradeActive\s*\?\s*Visibility\.Visible\s*:\s*Visibility\.Collapsed;")
            .Should().BeTrue("the progress bar hides when the operation ends");

        Regex.IsMatch(update, @"CheckAppUpdateButton\.IsEnabled\s*=\s*!state\.IsCheckingAppUpdate\s*&&\s*!state\.IsUpgradeActive;").Should().BeTrue();
        Regex.IsMatch(update, @"InstallAppUpdateButton\.IsEnabled\s*=\s*state\.AppUpdateAvailable\s*&&\s*!state\.IsCheckingAppUpdate\s*&&\s*!state\.IsUpgradeActive;").Should().BeTrue();
        Regex.IsMatch(update, @"DeferAppUpdateButton\.IsEnabled\s*=\s*state\.AppUpdateAvailable\s*&&\s*!state\.IsCheckingAppUpdate\s*&&\s*!state\.IsUpgradeActive;").Should().BeTrue();
        Regex.IsMatch(update, @"CheckWslcUpdateButton\.IsEnabled\s*=\s*!state\.IsCheckingWslcUpdate\s*&&\s*!state\.IsUpgradeActive;").Should().BeTrue();
        Regex.IsMatch(update, @"UpdateWslcButton\.IsEnabled\s*=\s*state\.WslcUpdateAvailable\s*&&\s*!state\.IsCheckingWslcUpdate\s*&&\s*!state\.IsUpgradeActive;").Should().BeTrue();

        update.Should().NotContain("UpdateChannelBox.IsEnabled");
        update.Should().NotContain("AiEnabledToggle.IsEnabled");
        update.Should().NotContain("StorageFreeWarnBox.IsEnabled");
    }
}

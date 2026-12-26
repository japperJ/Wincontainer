using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class UpdateProgressContractTests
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
    public void SettingsViewModel_InstallAppUpdateAsync_ShouldForwardProgressIntoSharedUpdateState()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var install = TestSource.ExtractMethod(source, "InstallAppUpdateAsync");

        Regex.IsMatch(
                install,
                @"await UpdateService\.DownloadAndApplyAsync\(\s*update,\s*UpdateChannel,\s*percent\s*=>\s*_updateState\.ReportWinContainersUpdateProgress\(percent\)\s*\)",
                RegexOptions.Singleline)
            .Should().BeTrue("the update service percent callback must feed the shared update state");
    }

    [Fact]
    public void SettingsViewModel_InstallAppUpdateAsync_ShouldClassifyOutcomesKeepWordingLogAndClearInFinally()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var install = TestSource.ExtractMethod(source, "InstallAppUpdateAsync");

        install.Should().Contain("Portable update downloaded. Restart from the new folder to finish the update.");
        install.Should().Contain("Update downloaded. WinContainers will restart to apply it.");
        install.Should().Contain("Update install failed: {ex.Message}");
        install.Should().Contain("_output.Write(status, LogLevel.Error);");
        install.Should().Contain("outcome = UpdateOutcome.Completed;");

        var cancelIndex = install.IndexOf("catch (OperationCanceledException)", StringComparison.Ordinal);
        var failureIndex = install.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
        cancelIndex.Should().BeGreaterThanOrEqualTo(0, "a cancelled WinContainers update is classified as cancelled");
        failureIndex.Should().BeGreaterThan(cancelIndex, "cancellation must be handled before the generic failure catch");
        var cancelBlock = TestSource.ExtractBlockAfter(install, "catch (OperationCanceledException)");
        cancelBlock.Should().Contain("outcome = UpdateOutcome.Cancelled;");
        cancelBlock.Should().Contain("_output.Write(_updateState.AppUpdateStatus, LogLevel.Info);");

        var finallyIndex = install.IndexOf("finally", StringComparison.Ordinal);
        finallyIndex.Should().BeGreaterThan(failureIndex);
        var finallyBlock = TestSource.ExtractBlockAfter(install, "finally");
        finallyBlock.Should().Contain("_updateState.ClearUpdateActivity(outcome);");
        finallyBlock.Should().Contain("_updateState.IsCheckingAppUpdate = false;");
    }

    [Fact]
    public void SettingsViewModel_ShouldExposeLiveUpdateStateSnapshotForSettingsPage()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");

        source.Should().Contain("public UpdateStateSnapshot UpdateState => _updateState.Current;");
        source.Should().Contain("public event EventHandler? UpdateStateChanged");
        source.Should().Contain("add => _updateState.StateChanged += value;");
        source.Should().Contain("remove => _updateState.StateChanged -= value;");
        source.Should().NotContain("IsWinContainersUpgradeActive");
        source.Should().NotContain("IsWslcUpgradeActive");
        source.Should().NotContain("UpgradePercent");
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

        var progressBar = TestSource.ExtractXamlOpeningTag(xaml, "AppUpdateProgressBar");
        progressBar.Should().Contain("Minimum=\"0\"");
        progressBar.Should().Contain("Maximum=\"100\"");
        progressBar.Should().Contain("IsIndeterminate=\"False\"");
        progressBar.Should().Contain("Visibility=\"Collapsed\"");
        progressBar.Should().Contain("AutomationProperties.Name=\"WinContainers update download progress\"");
        progressBar.Should().Contain("AutomationProperties.AutomationId=\"AppUpdateProgressBar\"");
    }

    [Fact]
    public void SettingsPageXaml_ShouldNotAddCancelControlToUpdateCards()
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
    public void SettingsPage_ShouldSubscribeToUpdateStateAndRefreshLive()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");

        codeBehind.Should().Contain("Unloaded += SettingsPage_Unloaded;");
        codeBehind.Should().Contain("_viewModel.UpdateStateChanged += SettingsPage_UpdateStateChanged;");

        var unloaded = TestSource.ExtractMethod(codeBehind, "SettingsPage_Unloaded");
        unloaded.Should().Contain("_viewModel.UpdateStateChanged -= SettingsPage_UpdateStateChanged;");

        var changed = TestSource.ExtractMethod(codeBehind, "SettingsPage_UpdateStateChanged");
        changed.Should().Contain("if (!IsLoaded)");
        changed.Should().Contain("UpdateUpdatesDisplay();");

        var loaded = TestSource.ExtractMethod(codeBehind, "SettingsPage_Loaded");
        var unsubscribeIndex = loaded.IndexOf("_viewModel.UpdateStateChanged -= SettingsPage_UpdateStateChanged;", StringComparison.Ordinal);
        var subscribeIndex = loaded.IndexOf("_viewModel.UpdateStateChanged += SettingsPage_UpdateStateChanged;", StringComparison.Ordinal);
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
    public void SettingsPage_AsyncClickHandlers_ShouldStopUpdatingUiAfterUnload()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");

        AssertGuardedUpdate(codeBehind, "InstallAppUpdateButton_Click", "await _viewModel.InstallAppUpdateAsync();");
        AssertGuardedUpdate(codeBehind, "CheckAppUpdateButton_Click", "await _viewModel.CheckAppUpdateAsync();");
        AssertGuardedUpdate(codeBehind, "CheckWslcUpdateButton_Click", "await _viewModel.CheckWslcUpdateAsync();");
        AssertGuardedUpdate(codeBehind, "RefreshStorageButton_Click", "await _viewModel.RefreshStorageAsync();", "UpdateStorageDisplay();");
        AssertGuardedUpdate(codeBehind, "ApplyStorageThresholdsButton_Click", "await _viewModel.RefreshStorageAsync();", "UpdateStorageDisplay();");

        var updateWslc = TestSource.ExtractMethod(codeBehind, "UpdateWslcButton_Click");
        var installCallIndex = updateWslc.IndexOf("await _viewModel.UpdateWslcAsync();", StringComparison.Ordinal);
        var installGuardIndex = updateWslc.IndexOf("if (!IsLoaded) return;", installCallIndex, StringComparison.Ordinal);
        var statusIndex = updateWslc.IndexOf("UpdateStatusDisplay();", installCallIndex, StringComparison.Ordinal);
        installCallIndex.Should().BeGreaterThanOrEqualTo(0);
        installGuardIndex.Should().BeGreaterThan(installCallIndex);
        statusIndex.Should().BeGreaterThan(installGuardIndex);

        var showCallIndex = updateWslc.IndexOf("await dialog.ShowAsync()", StringComparison.Ordinal);
        var showGuardIndex = updateWslc.IndexOf("if (!IsLoaded) return;", showCallIndex, StringComparison.Ordinal);
        showGuardIndex.Should().BeGreaterThan(showCallIndex);
    }

    [Fact]
    public void SettingsPage_UpdateUpdatesDisplay_ShouldProjectSharedSnapshotThroughDisplayHelper()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var update = TestSource.ExtractMethod(codeBehind, "UpdateUpdatesDisplay");

        update.Should().Contain("var display = UpdateSettingsDisplay.FromSnapshot(_viewModel.UpdateState);");
        Regex.Matches(update, @"_viewModel\.UpdateState\b").Count
            .Should().Be(1, "the UI must read one coherent snapshot instead of repeated torn queries");

        update.Should().Contain("AppUpdateStatusText.Text = display.AppUpdateStatus;");
        update.Should().Contain("AppUpdateProgressBar.IsIndeterminate = display.IsAppProgressIndeterminate;");
        update.Should().Contain("AppUpdateProgressBar.Value = display.AppProgressValue;");
        update.Should().Contain("CheckAppUpdateButton.IsEnabled = display.IsCheckAppUpdateEnabled;");
        update.Should().Contain("InstallAppUpdateButton.IsEnabled = display.IsInstallAppUpdateEnabled;");
        update.Should().Contain("DeferAppUpdateButton.IsEnabled = display.IsDeferAppUpdateEnabled;");
        update.Should().Contain("WslcUpdateStatusText.Text = display.WslcUpdateStatus;");
        update.Should().Contain("WslcUpdateProgressBar.IsIndeterminate = display.IsWslcProgressIndeterminate;");
        update.Should().Contain("CheckWslcUpdateButton.IsEnabled = display.IsCheckWslcUpdateEnabled;");
        update.Should().Contain("UpdateWslcButton.IsEnabled = display.IsUpdateWslcEnabled;");

        update.Should().NotContain("IsUpdateActive");
        update.Should().NotContain("IsWinContainersUpdateActive");
        update.Should().NotContain("IsWslcUpdateActive");
        update.Should().NotContain("UpdateChannelBox.IsEnabled");
        update.Should().NotContain("AiEnabledToggle.IsEnabled");
        update.Should().NotContain("StorageFreeWarnBox.IsEnabled");
    }

    private static void AssertGuardedUpdate(
        string codeBehind,
        string handlerName,
        string awaitExpression,
        string finalCall = "UpdateStatusDisplay();")
    {
        var handler = TestSource.ExtractMethod(codeBehind, handlerName);
        var awaitIndex = handler.IndexOf(awaitExpression, StringComparison.Ordinal);
        var guardIndex = handler.IndexOf("if (!IsLoaded) return;", awaitIndex, StringComparison.Ordinal);
        var callIndex = handler.IndexOf(finalCall, guardIndex, StringComparison.Ordinal);

        awaitIndex.Should().BeGreaterThanOrEqualTo(0, $"{handlerName} awaits the operation");
        guardIndex.Should().BeGreaterThan(awaitIndex, $"{handlerName} must re-check IsLoaded after the await");
        callIndex.Should().BeGreaterThan(guardIndex, $"{handlerName} must not update controls after the page unloads");
    }
}

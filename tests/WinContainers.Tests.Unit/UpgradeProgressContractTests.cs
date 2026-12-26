using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class UpgradeProgressContractTests
{
    [Fact]
    public void UpdateService_DownloadAndApplyAsync_ShouldForwardIntegerProgressCallback()
    {
        var source = AppSource.Read("UpdateService.cs");
        var download = ExtractMethod(source, "DownloadAndApplyAsync");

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
        var install = ExtractMethod(source, "InstallAppUpdateAsync");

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
        var install = ExtractMethod(source, "InstallAppUpdateAsync");

        install.Should().Contain("Portable update downloaded. Restart from the new folder to finish the update.");
        install.Should().Contain("Update downloaded. WinContainers will restart to apply it.");
        install.Should().Contain("Update install failed: {ex.Message}");
        install.Should().Contain("_output.Write(AppUpdateStatus, LogLevel.Error);");
        var finallyIndex = install.IndexOf("finally", StringComparison.Ordinal);
        finallyIndex.Should().BeGreaterThan(0);
        install[finallyIndex..].Should().Contain("_upgradeState.ClearUpgradeActivity();");
    }

    [Fact]
    public void UpgradeStateService_ShouldPublishLiveWinContainersStatusFromProgressCallbacks()
    {
        var source = AppSource.Read("Services/UpgradeStateService.cs");
        var report = ExtractMethod(source, "ReportWinContainersUpgradeProgress");

        report.Should().Contain("_activity.UpdatePercent(percent)");
        report.Should().Contain("_appUpdateStatus = _activity.StatusText ?? _appUpdateStatus;");
        report.Should().Contain("RaiseStateChanged();");
    }

    [Fact]
    public void SettingsViewModel_ShouldExposeLiveUpgradeStateForSettingsPage()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");

        source.Should().Contain("public bool IsUpgradeActive => _upgradeState.IsUpgradeActive;");
        source.Should().Contain("public bool IsWinContainersUpgradeActive => _upgradeState.ActiveUpgradeKind == UpgradeKind.WinContainers;");
        source.Should().Contain("public int? UpgradePercent => _upgradeState.UpgradePercent;");
        source.Should().Contain("public event EventHandler? UpgradeStateChanged");
        source.Should().Contain("add => _upgradeState.StateChanged += value;");
        source.Should().Contain("remove => _upgradeState.StateChanged -= value;");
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

        var progressStart = xaml.LastIndexOf("<ProgressBar", progressIndex, StringComparison.Ordinal);
        progressStart.Should().BeGreaterThanOrEqualTo(0);
        var progressEnd = xaml.IndexOf("/>", progressIndex, StringComparison.Ordinal);
        progressEnd.Should().BeGreaterThan(progressIndex);
        var progressBar = xaml[progressStart..(progressEnd + 2)];

        progressBar.Should().Contain("Minimum=\"0\"");
        progressBar.Should().Contain("Maximum=\"100\"");
        progressBar.Should().Contain("IsIndeterminate=\"False\"");
        progressBar.Should().Contain("Visibility=\"Collapsed\"");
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

        var unloaded = ExtractMethod(codeBehind, "SettingsPage_Unloaded");
        unloaded.Should().Contain("_viewModel.UpgradeStateChanged -= SettingsPage_UpgradeStateChanged;");

        var changed = ExtractMethod(codeBehind, "SettingsPage_UpgradeStateChanged");
        changed.Should().Contain("UpdateUpdatesDisplay();");

        var loaded = ExtractMethod(codeBehind, "SettingsPage_Loaded");
        loaded.Should().Contain("_viewModel.UpgradeStateChanged += SettingsPage_UpgradeStateChanged;");
        loaded.Should().Contain("UpdateStatusDisplay();");
        var subscribeIndex = loaded.IndexOf("_viewModel.UpgradeStateChanged += SettingsPage_UpgradeStateChanged;", StringComparison.Ordinal);
        var immediateIndex = loaded.IndexOf("UpdateUpdatesDisplay();", StringComparison.Ordinal);
        var loadIndex = loaded.IndexOf("await _viewModel.LoadAsync();", StringComparison.Ordinal);
        var rehydrateIndex = loaded.IndexOf("UpdateStatusDisplay();", StringComparison.Ordinal);
        subscribeIndex.Should().BeGreaterThanOrEqualTo(0);
        immediateIndex.Should().BeGreaterThan(subscribeIndex, "revisiting Settings shows live state immediately");
        loadIndex.Should().BeGreaterThan(immediateIndex);
        rehydrateIndex.Should().BeGreaterThan(loadIndex, "Settings rehydrates the final update status after loading");
    }

    [Fact]
    public void SettingsPage_UpdateStatusDisplay_ShouldRefreshUpdatesThroughSharedDisplayHelper()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var status = ExtractMethod(codeBehind, "UpdateStatusDisplay");

        status.Should().Contain("EndpointText.Text = _viewModel.StatusText;");
        status.Should().Contain("UpdateUpdatesDisplay();");
    }

    [Fact]
    public void SettingsPage_UpdateUpdatesDisplay_ShouldDriveProgressAndDisableBothSectionsWhileUpgrading()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var update = ExtractMethod(codeBehind, "UpdateUpdatesDisplay");

        update.Should().Contain("AppUpdateStatusText.Text = _viewModel.AppUpdateStatus;");
        update.Should().Contain("WslcUpdateStatusText.Text = _viewModel.WslcUpdateStatus;");
        update.Should().Contain("AppUpdateProgressBar.IsIndeterminate = false;");

        Regex.IsMatch(
                update,
                @"AppUpdateProgressBar\.Value\s*=\s*_viewModel\.IsWinContainersUpgradeActive\s*\?\s*_viewModel\.UpgradePercent\s*\?\?\s*0\s*:\s*0;")
            .Should().BeTrue("the progress bar shows the live percent while the WinContainers update is active");
        Regex.IsMatch(
                update,
                @"AppUpdateProgressBar\.Visibility\s*=\s*_viewModel\.IsWinContainersUpgradeActive\s*\?\s*Visibility\.Visible\s*:\s*Visibility\.Collapsed;")
            .Should().BeTrue("the progress bar hides when the operation ends");

        Regex.IsMatch(update, @"CheckAppUpdateButton\.IsEnabled\s*=\s*!_viewModel\.IsCheckingAppUpdate\s*&&\s*!_viewModel\.IsUpgradeActive;").Should().BeTrue();
        Regex.IsMatch(update, @"InstallAppUpdateButton\.IsEnabled\s*=\s*_viewModel\.AppUpdateAvailable\s*&&\s*!_viewModel\.IsCheckingAppUpdate\s*&&\s*!_viewModel\.IsUpgradeActive;").Should().BeTrue();
        Regex.IsMatch(update, @"DeferAppUpdateButton\.IsEnabled\s*=\s*_viewModel\.AppUpdateAvailable\s*&&\s*!_viewModel\.IsCheckingAppUpdate\s*&&\s*!_viewModel\.IsUpgradeActive;").Should().BeTrue();
        Regex.IsMatch(update, @"CheckWslcUpdateButton\.IsEnabled\s*=\s*!_viewModel\.IsCheckingWslcUpdate\s*&&\s*!_viewModel\.IsUpgradeActive;").Should().BeTrue();
        Regex.IsMatch(update, @"UpdateWslcButton\.IsEnabled\s*=\s*_viewModel\.WslcUpdateAvailable\s*&&\s*!_viewModel\.IsCheckingWslcUpdate\s*&&\s*!_viewModel\.IsUpgradeActive;").Should().BeTrue();

        update.Should().NotContain("UpdateChannelBox.IsEnabled");
        update.Should().NotContain("AiEnabledToggle.IsEnabled");
        update.Should().NotContain("StorageFreeWarnBox.IsEnabled");
    }

    private static string ExtractMethod(string source, string methodName)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var signature = new Regex($@"\b{Regex.Escape(methodName)}\s*\(");
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].TrimStart();
            if (trimmed.Length == lines[index].Length ||
                !(trimmed.StartsWith("private ", StringComparison.Ordinal)
                  || trimmed.StartsWith("public ", StringComparison.Ordinal)
                  || trimmed.StartsWith("internal ", StringComparison.Ordinal)
                  || trimmed.StartsWith("protected ", StringComparison.Ordinal)
                  || trimmed.StartsWith("static ", StringComparison.Ordinal))
                || !signature.IsMatch(lines[index]))
            {
                continue;
            }

            var indent = lines[index][..(lines[index].Length - trimmed.Length)];
            var closing = indent + "}";
            for (var end = index + 1; end < lines.Length; end++)
            {
                if (lines[end].TrimEnd() == closing)
                {
                    return string.Join("\n", lines[index..(end + 1)]);
                }
            }
        }

        throw new InvalidOperationException($"Method '{methodName}' was not found in the source.");
    }
}

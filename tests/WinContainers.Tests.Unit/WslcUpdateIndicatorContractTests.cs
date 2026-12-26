using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class WslcUpdateIndicatorContractTests
{
    [Fact]
    public void WslcUpdate_ShouldStartAfterInAppConfirmationAndBeforeElevatedInstallerCall()
    {
        var page = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var viewModel = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var handler = TestSource.ExtractMethod(page, "UpdateWslcButton_Click");
        var update = TestSource.ExtractMethod(viewModel, "UpdateWslcAsync");

        var showIndex = handler.IndexOf("ShowAsync", StringComparison.Ordinal);
        var primaryIndex = handler.IndexOf("ContentDialogResult.Primary", StringComparison.Ordinal);
        var updateCallIndex = handler.IndexOf("_viewModel.UpdateWslcAsync(", StringComparison.Ordinal);
        showIndex.Should().BeGreaterThanOrEqualTo(0);
        primaryIndex.Should().BeGreaterThan(showIndex);
        updateCallIndex.Should().BeGreaterThan(primaryIndex);
        Regex.Matches(handler, @"_viewModel\.UpdateWslcAsync\s*\(").Count
            .Should().Be(1, "only the confirmed Continue path may start the update");

        var returnMatch = Regex.Match(handler[primaryIndex..], @"\)\s*\{?\s*return\s*;");
        returnMatch.Success.Should().BeTrue("declining the in-app confirmation must not start an update");
        var guardIndex = primaryIndex + returnMatch.Index;
        updateCallIndex.Should().BeGreaterThan(guardIndex);
        handler.Should().NotContain("TryStartWslcUpgrade");
        handler.Should().NotContain("ClearUpgradeActivity");

        var startIndex = update.IndexOf("TryStartWslcUpgrade(update.Version)", StringComparison.Ordinal);
        var installIndex = update.IndexOf("await _wslcUpdateService.InstallAsync(", StringComparison.Ordinal);
        startIndex.Should().BeGreaterThanOrEqualTo(0);
        installIndex.Should().BeGreaterThan(
            startIndex,
            "the active indicator starts after in-app confirmation and before the elevated installer call");
        Regex.Match(update[..startIndex], @"\bif\s*\(\s*update\s+is\s+null\s*\)").Success
            .Should().BeTrue("no activity starts when there is no confirmed update available");

        var startHelper = TestSource.ExtractMethod(viewModel, "TryStartWslcUpgrade");
        startHelper.Should().Contain("_upgradeState.TryStartWslcUpgrade(version)");
    }

    [Fact]
    public void WslcUpdate_ShouldSetTerminalOutcomeAndClearInFinallyBeforePostUpdateRefresh()
    {
        var viewModel = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var update = TestSource.ExtractMethod(viewModel, "UpdateWslcAsync");
        var tryBody = TestSource.ExtractBlockAfter(update, "try");
        var cancellationBody = TestSource.ExtractBlockAfter(update, "catch (OperationCanceledException)");
        var failureBody = TestSource.ExtractBlockAfter(update, "catch (Exception ex)");
        var clearFinallyBody = TestSource.ExtractBlockAfter(update, "finally");
        var loadIndex = update.IndexOf("await LoadAsync();", StringComparison.Ordinal);

        Regex.Matches(update, @"_wslcUpdateService\.InstallAsync\s*\(").Count
            .Should().Be(1);
        Regex.Matches(update, "ClearUpgradeActivity").Count
            .Should().Be(1, "the active state clears once, on every exit path");

        tryBody.Should().Contain("await _wslcUpdateService.InstallAsync(update);");
        tryBody.Should().Contain("_upgradeState.WslcUpdateStatus = \"WSLC updated. Restart Windows if wslc is not available yet.\";");
        tryBody.Should().Contain("_upgradeState.WslcUpdateAvailable = false;");
        tryBody.Should().Contain("_upgradeState.AvailableWslcUpdate = null;");
        tryBody.Should().Contain("outcome = UpgradeOutcome.Completed;");
        tryBody.Should().NotContain("ClearUpgradeActivity");
        tryBody.Should().NotContain("return;", "no success exit can bypass clearing the active upgrade");

        cancellationBody.Should().Contain("outcome = UpgradeOutcome.Cancelled;");
        cancellationBody.Should().Contain("_upgradeState.WslcUpdateStatus = \"Update cancelled.\";");
        cancellationBody.Should().Contain("_output.Write(_upgradeState.WslcUpdateStatus, LogLevel.Info);");
        cancellationBody.Should().NotContain("ClearUpgradeActivity", "the finally block owns clearing for cancellation");

        failureBody.Should().Contain("outcome = UpgradeOutcome.Failed;");
        failureBody.Should().Contain("WSLC update failed: {ex.Message}");
        failureBody.Should().Contain("_output.Write(status, LogLevel.Error);");
        failureBody.Should().NotContain("ClearUpgradeActivity", "the finally block owns clearing for failure and timeout");

        clearFinallyBody.Should().Contain("_upgradeState.ClearUpgradeActivity(outcome);");
        var clearIndex = clearFinallyBody.IndexOf("_upgradeState.ClearUpgradeActivity(outcome);", StringComparison.Ordinal);
        clearIndex.Should().BeGreaterThanOrEqualTo(0);
        loadIndex.Should().BeGreaterThan(
            update.IndexOf("_upgradeState.ClearUpgradeActivity(outcome);", StringComparison.Ordinal),
            "the indicator clears and announces completion before the post-update refresh");

        var refreshSource = update[loadIndex..];
        refreshSource.Should().Contain("catch (Exception ex)");
        refreshSource.Should().Contain("_output.Write($\"WSLC update refresh failed: {ex.Message}\", LogLevel.Warning);");
        refreshSource.Should().NotContain("WslcUpdateStatus", "a refresh failure must not overwrite the success status");
        refreshSource.Should().Contain("_upgradeState.IsCheckingWslcUpdate = false;");
        Regex.Matches(update, @"\bfinally\b").Count
            .Should().Be(2, "clearing upgrade activity and resetting the checking flag stay on separate exits");
    }

    [Fact]
    public void WslcUpdateCardXaml_ShouldContainIndeterminateProgressBarBetweenStatusAndActions()
    {
        var xaml = AppSource.Read("Pages/SettingsPage.xaml");
        var statusIndex = xaml.IndexOf("x:Name=\"WslcUpdateStatusText\"", StringComparison.Ordinal);
        var progressIndex = xaml.IndexOf("x:Name=\"WslcUpdateProgressBar\"", StringComparison.Ordinal);
        var buttonsIndex = xaml.IndexOf("x:Name=\"CheckWslcUpdateButton\"", StringComparison.Ordinal);

        statusIndex.Should().BeGreaterThanOrEqualTo(0);
        progressIndex.Should().BeGreaterThan(statusIndex, "progress sits under the WSLC status line");
        buttonsIndex.Should().BeGreaterThan(progressIndex, "progress sits above the WSLC update actions");

        var progressBar = TestSource.ExtractXamlElement(xaml, "WslcUpdateProgressBar");
        progressBar.Should().Contain("IsIndeterminate=\"True\"");
        progressBar.Should().Contain("Visibility=\"Collapsed\"");
        progressBar.Should().Contain("AutomationProperties.Name=\"WSLC update progress\"");
        progressBar.Should().Contain("AutomationProperties.AutomationId=\"WslcUpdateProgressBar\"");
    }

    [Fact]
    public void Settings_ShouldWireWslcIndeterminateProgressBarToSharedUpgradeState()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var display = TestSource.ExtractMethod(codeBehind, "UpdateUpdatesDisplay");

        display.Should().Contain("var state = _viewModel.UpgradeState;");
        display.Should().Contain("WslcUpdateStatusText.Text = state.WslcUpdateStatus;");
        display.Should().Contain("WslcUpdateProgressBar.IsIndeterminate = true;");
        Regex.IsMatch(
                display,
                @"WslcUpdateProgressBar\.Visibility\s*=\s*state\.IsWslcUpgradeActive\s*\?\s*Visibility\.Visible\s*:\s*Visibility\.Collapsed;")
            .Should().BeTrue("the indeterminate WSLC progress bar appears only while the WSLC upgrade is active");
    }

    [Fact]
    public void SettingsPage_ShouldDisableBothUpgradeSectionsWhileEitherUpgradeIsActiveAndReenableWhenItEnds()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var service = AppSource.Read("Services/UpgradeStateService.cs");
        var update = TestSource.ExtractMethod(codeBehind, "UpdateUpdatesDisplay");

        string[] buttons =
        [
            "CheckAppUpdateButton",
            "InstallAppUpdateButton",
            "DeferAppUpdateButton",
            "CheckWslcUpdateButton",
            "UpdateWslcButton",
        ];
        foreach (var button in buttons)
        {
            Regex.IsMatch(
                    update,
                    $@"{button}\.IsEnabled\s*=\s*[^;]*!\s*state\.IsUpgradeActive\s*;")
                .Should().BeTrue($"{button} must be disabled whenever either upgrade is active");
        }

        update.Should().NotContain("IsWinContainersUpgradeActive && ");
        update.Should().NotContain("IsWslcUpgradeActive && ");
        service.Should().Contain("if (_activity.IsActive)");
        TestSource.ExtractMethod(service, "ClearUpgradeActivity").Should().Contain("_activity.Clear();");
    }

    [Fact]
    public void TitleBarIndicator_ShouldRenderIndeterminateWslcFormAndClearWhenOperationEnds()
    {
        var xaml = AppSource.Read("MainWindow.xaml");
        var codeBehind = AppSource.Read("MainWindow.xaml.cs");
        var update = TestSource.ExtractMethod(codeBehind, "UpdateUpgradeIndicator");

        xaml.Should().Contain("x:Name=\"UpgradeIndicatorProgressRing\"");
        xaml.Should().Contain("x:Name=\"UpgradeIndicatorPercentText\"");
        update.Should().Contain("var state = _upgradeState.Current;");
        update.Should().Contain("var isActive = state.IsUpgradeActive;");
        update.Should().Contain("var isIndeterminate = state.IsUpgradeIndeterminate;");
        update.Should().Contain("UpgradeIndicatorProgressRing.IsActive = true;");
        update.Should().Contain("UpgradeIndicatorProgressRing.IsIndeterminate = isIndeterminate;");
        update.Should().Contain("UpgradeIndicatorPercentText.Text = isIndeterminate ? string.Empty : $\"{percent}%\";");
        update.Should().Contain("UpgradeIndicatorPercentText.Visibility = isIndeterminate ? Visibility.Collapsed : Visibility.Visible;");
        update.Should().Contain("ToolTipService.SetToolTip(UpgradeIndicatorButton, state.UpgradeTooltip);");
        update.Should().Contain("AutomationProperties.SetName(UpgradeIndicatorButton, state.UpgradeAccessibleName);");
        update.Should().NotContain("?? _upgradeState");

        var elseIndex = update.IndexOf("else", StringComparison.Ordinal);
        elseIndex.Should().BeGreaterThanOrEqualTo(0);
        var inactive = update[elseIndex..];
        inactive.Should().Contain("UpgradeIndicatorProgressRing.IsActive = false;");
        inactive.Should().Contain("UpgradeIndicatorProgressRing.IsIndeterminate = false;");
        inactive.Should().Contain("UpgradeIndicatorPercentText.Text = string.Empty;");
        inactive.Should().Contain("ToolTipService.SetToolTip(UpgradeIndicatorButton, null);");
        inactive.Should().Contain("AutomationProperties.SetName(UpgradeIndicatorButton, IdleIndicatorAutomationName);");
    }
}

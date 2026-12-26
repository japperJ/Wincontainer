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
        handler.Should().NotContain("TryStartWslcUpdate");
        handler.Should().NotContain("ClearUpdateActivity");

        var startIndex = update.IndexOf("TryStartWslcUpdate(update.Version, out var startError)", StringComparison.Ordinal);
        var installIndex = update.IndexOf("await _wslcUpdateService.InstallAsync(", StringComparison.Ordinal);
        startIndex.Should().BeGreaterThanOrEqualTo(0);
        installIndex.Should().BeGreaterThan(
            startIndex,
            "the active indicator starts after in-app confirmation and before the elevated installer call");
        Regex.Match(update[..startIndex], @"\bif\s*\(\s*update\s+is\s+null\s*\)").Success
            .Should().BeTrue("no activity starts when there is no confirmed update available");

        var startHelper = TestSource.ExtractMethod(viewModel, "TryStartWslcUpdate");
        startHelper.Should().Contain("_updateState.TryStartWslcUpdate(version)");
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
        Regex.Matches(update, "ClearUpdateActivity").Count
            .Should().Be(1, "the active state clears once, on every exit path");

        tryBody.Should().Contain("await _wslcUpdateService.InstallAsync(update);");
        tryBody.Should().Contain("_updateState.WslcUpdateStatus = \"WSLC updated. Restart Windows if wslc is not available yet.\";");
        tryBody.Should().Contain("_updateState.WslcUpdateAvailable = false;");
        tryBody.Should().Contain("_updateState.AvailableWslcUpdate = null;");
        tryBody.Should().Contain("outcome = UpdateOutcome.Completed;");
        tryBody.Should().NotContain("ClearUpdateActivity");
        tryBody.Should().NotContain("return;", "no success exit can bypass clearing the active update");

        cancellationBody.Should().Contain("outcome = UpdateOutcome.Cancelled;");
        cancellationBody.Should().Contain("_updateState.WslcUpdateStatus = \"Update cancelled.\";");
        cancellationBody.Should().Contain("_output.Write(_updateState.WslcUpdateStatus, LogLevel.Info);");
        cancellationBody.Should().NotContain("ClearUpdateActivity", "the finally block owns clearing for cancellation");

        failureBody.Should().Contain("outcome = UpdateOutcome.Failed;");
        failureBody.Should().Contain("WSLC update failed: {ex.Message}");
        failureBody.Should().Contain("_output.Write(status, LogLevel.Error);");
        failureBody.Should().NotContain("ClearUpdateActivity", "the finally block owns clearing for failure and timeout");

        clearFinallyBody.Should().Contain("_updateState.ClearUpdateActivity(outcome);");
        var clearIndex = clearFinallyBody.IndexOf("_updateState.ClearUpdateActivity(outcome);", StringComparison.Ordinal);
        clearIndex.Should().BeGreaterThanOrEqualTo(0);
        loadIndex.Should().BeGreaterThan(
            update.IndexOf("_updateState.ClearUpdateActivity(outcome);", StringComparison.Ordinal),
            "the indicator clears and announces completion before the post-update refresh");

        var refreshSource = update[loadIndex..];
        refreshSource.Should().Contain("catch (Exception ex)");
        refreshSource.Should().Contain("_output.Write($\"WSLC update refresh failed: {ex.Message}\", LogLevel.Warning);");
        refreshSource.Should().NotContain("WslcUpdateStatus", "a refresh failure must not overwrite the success status");
        refreshSource.Should().Contain("_updateState.IsCheckingWslcUpdate = false;");
        Regex.Matches(update, @"\bfinally\b").Count
            .Should().Be(2, "clearing update activity and resetting the checking flag stay on separate exits");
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

        var progressBar = TestSource.ExtractXamlOpeningTag(xaml, "WslcUpdateProgressBar");
        progressBar.Should().Contain("IsIndeterminate=\"True\"");
        progressBar.Should().Contain("Visibility=\"Collapsed\"");
        progressBar.Should().Contain("AutomationProperties.Name=\"WSLC update progress\"");
        progressBar.Should().Contain("AutomationProperties.AutomationId=\"WslcUpdateProgressBar\"");
    }

    [Fact]
    public void Settings_ShouldWireWslcIndeterminateProgressBarToSharedUpdateState()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var display = AppSource.Read("Services/UpdateSettingsDisplay.cs");
        var update = TestSource.ExtractMethod(codeBehind, "UpdateUpdatesDisplay");

        update.Should().Contain("var display = UpdateSettingsDisplay.FromSnapshot(_viewModel.UpdateState);");
        update.Should().Contain("WslcUpdateProgressBar.IsIndeterminate = display.IsWslcProgressIndeterminate;");
        update.Should().Contain("WslcUpdateProgressBar.Visibility = display.IsWslcProgressVisible");

        display.Should().Contain("var isWslcActive = state.IsWslcUpdateActive;");
        display.Should().Contain("IsWslcProgressVisible: isWslcActive,");
        display.Should().Contain("IsWslcProgressIndeterminate: true,");
    }

    [Fact]
    public void Settings_ShouldDisableBothUpdateActionSetsWhileEitherUpdateIsActive()
    {
        var display = AppSource.Read("Services/UpdateSettingsDisplay.cs");

        display.Should().Contain("var isBusy = state.IsUpdateActive;");
        display.Should().Contain("var canCheckApp = !state.IsCheckingAppUpdate && !isBusy;");
        display.Should().Contain("var canCheckWslc = !state.IsCheckingWslcUpdate && !isBusy;");
        display.Should().Contain("IsCheckAppUpdateEnabled: canCheckApp,");
        display.Should().Contain("IsInstallAppUpdateEnabled: canActOnAppUpdate,");
        display.Should().Contain("IsDeferAppUpdateEnabled: canActOnAppUpdate,");
        display.Should().Contain("IsCheckWslcUpdateEnabled: canCheckWslc,");
        display.Should().Contain("IsUpdateWslcEnabled: canActOnWslcUpdate);");
    }
}

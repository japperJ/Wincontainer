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
        var handler = ExtractMethod(page, "UpdateWslcButton_Click");
        var update = ExtractMethod(viewModel, "UpdateWslcAsync");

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

        var startIndex = update.IndexOf("_upgradeState.TryStartWslcUpgrade(", StringComparison.Ordinal);
        var installIndex = update.IndexOf("await _wslcUpdateService.InstallAsync(", StringComparison.Ordinal);
        startIndex.Should().BeGreaterThanOrEqualTo(0);
        installIndex.Should().BeGreaterThan(
            startIndex,
            "the active indicator starts after in-app confirmation and before the elevated installer call");
        update.Should().Contain("_upgradeState.TryStartWslcUpgrade(update.Version)");
        Regex.Match(update[..startIndex], @"\bif\s*\(\s*update\s+is\s+null\s*\)").Success
            .Should().BeTrue("no activity starts when there is no confirmed update available");
    }

    [Fact]
    public void WslcUpdate_ShouldClearActivityOnSuccessFailureTimeoutAndCancellation()
    {
        var viewModel = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var update = ExtractMethod(viewModel, "UpdateWslcAsync");

        var tryBody = ExtractBlockAfter(update, "try");
        var cancellationBody = ExtractBlockAfter(update, "catch (OperationCanceledException)");
        var failureBody = ExtractBlockAfter(update, "catch (Exception ex)");
        var finallyBody = ExtractBlockAfter(update, "finally");

        var tryIndex = update.IndexOf("\n        try\n", StringComparison.Ordinal);
        var cancellationIndex = update.IndexOf("catch (OperationCanceledException)", StringComparison.Ordinal);
        var failureIndex = update.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
        var finallyIndex = update.IndexOf("\n        finally\n", StringComparison.Ordinal);
        tryIndex.Should().BeGreaterThanOrEqualTo(0);
        cancellationIndex.Should().BeGreaterThan(tryIndex);
        failureIndex.Should().BeGreaterThan(cancellationIndex);
        finallyIndex.Should().BeGreaterThan(failureIndex);

        tryBody.Should().Contain("await _wslcUpdateService.InstallAsync(update);");
        tryBody.Should().Contain("WslcUpdateStatus = \"WSLC updated. Restart Windows if wslc is not available yet.\";");
        tryBody.Should().Contain("WslcUpdateAvailable = false;");
        tryBody.Should().Contain("_upgradeState.AvailableWslcUpdate = null;");
        var successClearIndex = tryBody.IndexOf("_upgradeState.ClearUpgradeActivity();", StringComparison.Ordinal);
        var loadIndex = tryBody.IndexOf("await LoadAsync();", StringComparison.Ordinal);
        successClearIndex.Should().BeGreaterThanOrEqualTo(0);
        loadIndex.Should().BeGreaterThan(successClearIndex, "the indicator clears before the post-update refresh");
        tryBody.Should().NotContain("return;", "no success exit can bypass clearing the active upgrade");

        cancellationBody.Should().Contain("WslcUpdateStatus = \"Update cancelled.\";");
        cancellationBody.Should().Contain("_output.Write(WslcUpdateStatus, LogLevel.Info);");
        cancellationBody.Should().NotContain("ClearUpgradeActivity", "the finally block owns clearing for cancellation");

        failureBody.Should().Contain("WslcUpdateStatus = $\"WSLC update failed: {ex.Message}\";");
        failureBody.Should().Contain("_output.Write(WslcUpdateStatus, LogLevel.Error);");
        failureBody.Should().NotContain("ClearUpgradeActivity", "the finally block owns clearing for failure and timeout");

        finallyBody.Should().Contain("_upgradeState.ClearUpgradeActivity();");
        finallyBody.Should().Contain("IsCheckingWslcUpdate = false;");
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

        var progressStart = xaml.LastIndexOf("<ProgressBar", progressIndex, StringComparison.Ordinal);
        progressStart.Should().BeGreaterThanOrEqualTo(0);
        var progressEnd = xaml.IndexOf("/>", progressIndex, StringComparison.Ordinal);
        progressEnd.Should().BeGreaterThan(progressIndex);
        var progressBar = xaml[progressStart..(progressEnd + 2)];

        progressBar.Should().Contain("x:Name=\"WslcUpdateProgressBar\"");
        progressBar.Should().Contain("IsIndeterminate=\"True\"");
        progressBar.Should().Contain("Visibility=\"Collapsed\"");
    }

    [Fact]
    public void Settings_ShouldWireWslcIndeterminateProgressBarToSharedUpgradeState()
    {
        var viewModel = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");

        viewModel.Should().Contain("public bool IsWslcUpgradeActive => _upgradeState.ActiveUpgradeKind == UpgradeKind.Wslc;");

        var display = ExtractMethod(codeBehind, "UpdateUpdatesDisplay");
        display.Should().Contain("WslcUpdateStatusText.Text = _viewModel.WslcUpdateStatus;");
        display.Should().Contain("WslcUpdateProgressBar.IsIndeterminate = true;");
        Regex.IsMatch(
                display,
                @"WslcUpdateProgressBar\.Visibility\s*=\s*_viewModel\.IsWslcUpgradeActive\s*\?\s*Visibility\.Visible\s*:\s*Visibility\.Collapsed;")
            .Should().BeTrue("the indeterminate WSLC progress bar appears only while the WSLC upgrade is active");
    }

    [Fact]
    public void SettingsPage_ShouldDisableBothUpgradeSectionsWhileEitherUpgradeIsActiveAndReenableWhenItEnds()
    {
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");
        var service = AppSource.Read("Services/UpgradeStateService.cs");
        var update = ExtractMethod(codeBehind, "UpdateUpdatesDisplay");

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
                    $@"{button}\.IsEnabled\s*=\s*[^;]*!\s*_viewModel\.IsUpgradeActive\s*;")
                .Should().BeTrue($"{button} must be disabled whenever either upgrade is active");
        }

        update.Should().NotContain("IsWinContainersUpgradeActive && ");
        update.Should().NotContain("IsWslcUpgradeActive && ");
        service.Should().Contain("return _activity.IsActive;");
        ExtractMethod(service, "ClearUpgradeActivity").Should().Contain("_activity.Clear();");
    }

    [Fact]
    public void TitleBarIndicator_ShouldRenderIndeterminateWslcFormAndClearWhenOperationEnds()
    {
        var xaml = AppSource.Read("MainWindow.xaml");
        var codeBehind = AppSource.Read("MainWindow.xaml.cs");
        var update = ExtractMethod(codeBehind, "UpdateUpgradeIndicator");

        xaml.Should().Contain("x:Name=\"UpgradeIndicatorProgressRing\"");
        xaml.Should().Contain("x:Name=\"UpgradeIndicatorPercentText\"");
        update.Should().Contain("var isIndeterminate = _upgradeState.IsUpgradeIndeterminate;");
        update.Should().Contain("UpgradeIndicatorButton.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;");
        update.Should().Contain("UpgradeIndicatorProgressRing.IsActive = true;");
        update.Should().Contain("UpgradeIndicatorProgressRing.IsIndeterminate = isIndeterminate;");
        update.Should().Contain("UpgradeIndicatorPercentText.Text = isIndeterminate ? string.Empty : $\"{percent}%\";");
        update.Should().Contain("UpgradeIndicatorPercentText.Visibility = isIndeterminate ? Visibility.Collapsed : Visibility.Visible;");
        update.Should().Contain("var tooltip = _upgradeState.UpgradeTooltip ?? _upgradeState.UpgradeStatusText;");
        update.Should().Contain("var accessibleName = _upgradeState.UpgradeAccessibleName ?? _upgradeState.UpgradeStatusText;");
        update.Should().Contain("ToolTipService.SetToolTip(UpgradeIndicatorButton, tooltip);");
        update.Should().Contain("AutomationProperties.SetName(UpgradeIndicatorButton, accessibleName");

        var elseIndex = update.IndexOf("else", StringComparison.Ordinal);
        elseIndex.Should().BeGreaterThanOrEqualTo(0);
        var inactive = update[elseIndex..];
        inactive.Should().Contain("UpgradeIndicatorProgressRing.IsActive = false;");
        inactive.Should().Contain("UpgradeIndicatorProgressRing.IsIndeterminate = false;");
        inactive.Should().Contain("UpgradeIndicatorPercentText.Text = string.Empty;");
        inactive.Should().Contain("ToolTipService.SetToolTip(UpgradeIndicatorButton, null);");
        inactive.Should().Contain("AutomationProperties.SetName(UpgradeIndicatorButton, \"Update download indicator\");");
    }

    private static string ExtractBlockAfter(string source, string marker)
    {
        var markerIndex = source.IndexOf(marker, StringComparison.Ordinal);
        markerIndex.Should().BeGreaterThanOrEqualTo(0, $"'{marker}' should exist");
        var openIndex = source.IndexOf('{', markerIndex + marker.Length);
        openIndex.Should().BeGreaterThan(markerIndex, $"'{marker}' should open a block");
        var depth = 0;
        for (var index = openIndex; index < source.Length; index++)
        {
            if (source[index] == '{')
            {
                depth++;
            }
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source[(openIndex + 1)..index];
                }
            }
        }

        throw new InvalidOperationException($"Block after '{marker}' was not closed.");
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

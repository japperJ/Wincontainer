using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class UpgradeStateContractTests
{
    [Fact]
    public void UpgradeStateService_ShouldBeRegisteredAsASingleton()
    {
        var source = AppSource.Read("App.xaml.cs");

        source.Should().Contain("services.AddSingleton<UpgradeStateService>();");
        source.Should().NotContain("AddTransient<UpgradeStateService>");
        source.Should().NotContain("AddScoped<UpgradeStateService>");
    }

    [Fact]
    public void UpgradeStateService_SourceShouldPublishImmutableSnapshotAndMarshalNotificationsOnTheUiThread()
    {
        var source = AppSource.Read("Services/UpgradeStateService.cs");
        var snapshot = AppSource.Read("Services/UpgradeStateSnapshot.cs");

        source.Should().Contain("public sealed class UpgradeStateService");
        source.Should().Contain("private readonly object _gate = new();");
        source.Should().Contain("private UpgradeStateSnapshot _current;");
        source.Should().Contain("public UpgradeStateSnapshot Current");
        source.Should().Contain("lock (_gate)");
        source.Should().Contain("UpgradeActivity");
        source.Should().Contain("event EventHandler? StateChanged");
        source.Should().Contain("event EventHandler<string>? AnnouncementRequested");
        source.Should().Contain("TryStartWinContainersUpgrade");
        source.Should().Contain("TryStartWslcUpgrade");
        source.Should().Contain("ReportWinContainersUpgradeProgress");
        source.Should().Contain("ClearUpgradeActivity(UpgradeOutcome outcome)");
        source.Should().Contain("public UpgradeStateService()");
        source.Should().Contain("public UpgradeStateService(DispatcherQueue? dispatcherQueue)");
        source.Should().Contain("DispatcherQueue.GetForCurrentThread()");
        source.Should().Contain("_dispatcher ?? App.DispatcherQueue");
        source.Should().Contain("HasThreadAccess");
        source.Should().Contain("TryEnqueue");
        source.Should().Contain("private void RunOnUiThread(Action action)");
        source.Should().Contain("notification dropped");

        source.Should().NotContain("IsBusy");
        source.Should().NotContain("ActiveUpgradeVersion");
        source.Should().NotContain("IsActiveUpgradePortable");

        snapshot.Should().Contain("public sealed record UpgradeStateSnapshot");
        snapshot.Should().Contain("UpgradeKind ActiveKind");
        snapshot.Should().Contain("int? UpgradePercent");
        snapshot.Should().Contain("string? UpgradeStatusText");
        snapshot.Should().Contain("string? UpgradeTooltip");
        snapshot.Should().Contain("string? UpgradeAccessibleName");
        snapshot.Should().Contain("bool IsCheckingAppUpdate");
        snapshot.Should().Contain("bool AppUpdateAvailable");
        snapshot.Should().Contain("string AppUpdateStatus");
        snapshot.Should().Contain("bool IsCheckingWslcUpdate");
        snapshot.Should().Contain("bool WslcUpdateAvailable");
        snapshot.Should().Contain("string WslcUpdateStatus");
        snapshot.Should().Contain("public bool IsUpgradeActive => ActiveKind != UpgradeKind.None;");
        snapshot.Should().Contain("public bool IsUpgradeIndeterminate => IsUpgradeActive && UpgradePercent is null;");
    }

    [Fact]
    public void UpgradeActivity_ShouldBeAPureCoreModel()
    {
        var source = TestSource.ReadRepository("src", "WinContainers.Core", "UpgradeActivity.cs");

        source.Should().Contain("namespace WinContainers.Core;");
        source.Should().NotContain("Microsoft.UI");
        source.Should().NotContain("Velopack");
        source.Should().NotContain("Windows.");
    }

    [Fact]
    public void SettingsViewModel_ShouldReadAndWriteUpdateSectionStateThroughTheSharedService()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");

        source.Should().Contain("private readonly UpgradeStateService _upgradeState;");
        source.Should().Contain("UpgradeStateService upgradeStateService");
        source.Should().Contain("_upgradeState = upgradeStateService;");
        source.Should().Contain("public UpgradeStateSnapshot UpgradeState => _upgradeState.Current;");

        source.Should().Contain("_upgradeState.IsCheckingAppUpdate = true;");
        source.Should().Contain("_upgradeState.IsCheckingAppUpdate = false;");
        source.Should().Contain("_upgradeState.AppUpdateAvailable = false;");
        source.Should().Contain("_upgradeState.AppUpdateAvailable = available;");
        source.Should().Contain("_upgradeState.AppUpdateStatus = status;");
        source.Should().Contain("_upgradeState.AvailableAppUpdate = update;");
        source.Should().Contain("_upgradeState.AvailableAppUpdate = null;");

        source.Should().Contain("_upgradeState.IsCheckingWslcUpdate = true;");
        source.Should().Contain("_upgradeState.IsCheckingWslcUpdate = false;");
        source.Should().Contain("_upgradeState.WslcUpdateAvailable = false;");
        source.Should().Contain("_upgradeState.WslcUpdateStatus = status;");
        source.Should().Contain("_upgradeState.AvailableWslcUpdate = update;");
        source.Should().Contain("_upgradeState.AvailableWslcUpdate = null;");

        source.Should().NotContain("private bool _isCheckingAppUpdate;");
        source.Should().NotContain("private bool _appUpdateAvailable;");
        source.Should().NotContain("private string _appUpdateStatus");
        source.Should().NotContain("private UpdateInfo? _availableAppUpdate;");
        source.Should().NotContain("private bool _isCheckingWslcUpdate;");
        source.Should().NotContain("private bool _wslcUpdateAvailable;");
        source.Should().NotContain("private string _wslcUpdateStatus");
        source.Should().NotContain("private WslcUpdateInfo? _availableWslcUpdate;");
    }

    [Fact]
    public void SettingsViewModel_ShouldUseSharedActiveUpgradeTransitionsAndDerivedWording()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");

        source.Should().NotContain("Downloading WinContainers");
        source.Should().NotContain("Downloading the portable update");
        source.Should().NotContain("Downloading WSLC");

        var install = TestSource.ExtractMethod(source, "InstallAppUpdateAsync");
        install.Should().Contain("_upgradeState.AvailableAppUpdate");
        install.Should().Contain("TryStartWinContainersUpgrade(update)");
        install.Should().Contain("_upgradeState.ClearUpgradeActivity(outcome);");
        var installStartIndex = install.IndexOf("TryStartWinContainersUpgrade(update)", StringComparison.Ordinal);
        var installDownloadIndex = install.IndexOf("await UpdateService.DownloadAndApplyAsync(", StringComparison.Ordinal);
        installStartIndex.Should().BeGreaterThanOrEqualTo(0);
        installDownloadIndex.Should().BeGreaterThan(installStartIndex, "the active indicator starts before the download");
        var installFinallyIndex = install.IndexOf("finally", StringComparison.Ordinal);
        installFinallyIndex.Should().BeGreaterThan(installDownloadIndex);
        install[installFinallyIndex..].Should().Contain("_upgradeState.ClearUpgradeActivity(outcome);");

        var winContainersStart = TestSource.ExtractMethod(source, "TryStartWinContainersUpgrade");
        winContainersStart.Should().Contain("_upgradeState.TryStartWinContainersUpgrade(GetUpdateVersion(update), IsPortable)");
        winContainersStart.Should().Contain("catch (ArgumentException)");

        var wslcUpdate = TestSource.ExtractMethod(source, "UpdateWslcAsync");
        wslcUpdate.Should().Contain("_upgradeState.AvailableWslcUpdate");
        wslcUpdate.Should().Contain("TryStartWslcUpgrade(update.Version)");
        wslcUpdate.Should().Contain("_upgradeState.ClearUpgradeActivity(outcome);");
        var wslcStartIndex = wslcUpdate.IndexOf("TryStartWslcUpgrade(update.Version)", StringComparison.Ordinal);
        var wslcInstallIndex = wslcUpdate.IndexOf("await _wslcUpdateService.InstallAsync(", StringComparison.Ordinal);
        wslcStartIndex.Should().BeGreaterThanOrEqualTo(0);
        wslcInstallIndex.Should().BeGreaterThan(wslcStartIndex, "the active indicator starts before the elevated installer call");
        var wslcFinallyIndex = wslcUpdate.IndexOf("finally", StringComparison.Ordinal);
        wslcFinallyIndex.Should().BeGreaterThan(wslcInstallIndex);
        wslcUpdate[wslcFinallyIndex..].Should().Contain("_upgradeState.ClearUpgradeActivity(outcome);");

        var wslcStart = TestSource.ExtractMethod(source, "TryStartWslcUpgrade");
        wslcStart.Should().Contain("_upgradeState.TryStartWslcUpgrade(version)");
        wslcStart.Should().Contain("catch (ArgumentException)");
    }

    [Fact]
    public void SettingsViewModel_LoadAsync_ShouldNotResetSharedUpdateState()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var load = TestSource.ExtractMethod(source, "LoadAsync");

        load.Should().NotContain("AppUpdateStatus");
        load.Should().NotContain("WslcUpdateStatus");
        load.Should().NotContain("AppUpdateAvailable");
        load.Should().NotContain("WslcUpdateAvailable");
        load.Should().NotContain("IsCheckingAppUpdate");
        load.Should().NotContain("IsCheckingWslcUpdate");
        load.Should().NotContain("_upgradeState");
    }

    [Fact]
    public void SettingsViewModel_DeferAppUpdate_ShouldCaptureTheAvailableUpdateOnceAndUseTheVersionHelper()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var defer = TestSource.ExtractMethod(source, "DeferAppUpdate");

        defer.Should().Contain("var update = _upgradeState.AvailableAppUpdate;");
        defer.Should().Contain("if (update is null)");
        Regex.Matches(defer, @"_upgradeState\.AvailableAppUpdate").Count
            .Should().Be(1, "the pending update must be captured once before reading its version");
        defer.Should().Contain("settings.DeferredUpdateVersion = GetUpdateVersion(update);");

        var versionHelper = TestSource.ExtractMethod(source, "GetUpdateVersion");
        versionHelper.Should().Contain("update.TargetFullRelease.Version.ToString();");
        Regex.Matches(source, @"TargetFullRelease\.Version").Count
            .Should().Be(1, "Velopack version projection stays behind one helper");
    }

    [Fact]
    public void SettingsViewModel_FailedTryStartValidation_ShouldNotLeaveCheckingFlagsStuck()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var install = TestSource.ExtractMethod(source, "InstallAppUpdateAsync");
        var installDownloadIndex = install.IndexOf("await UpdateService.DownloadAndApplyAsync(", StringComparison.Ordinal);
        installDownloadIndex.Should().BeGreaterThan(0);
        var installBeforeDownload = install[..installDownloadIndex];
        installBeforeDownload.Should().Contain("_upgradeState.IsCheckingAppUpdate = true;");
        installBeforeDownload.Should().Contain("_upgradeState.IsCheckingAppUpdate = false;");
        installBeforeDownload.Should().Contain("return;");
        install.Should().Contain("_upgradeState.IsCheckingAppUpdate = false;");

        var wslcUpdate = TestSource.ExtractMethod(source, "UpdateWslcAsync");
        var wslcInstallIndex = wslcUpdate.IndexOf("await _wslcUpdateService.InstallAsync(", StringComparison.Ordinal);
        wslcInstallIndex.Should().BeGreaterThan(0);
        var wslcBeforeInstall = wslcUpdate[..wslcInstallIndex];
        wslcBeforeInstall.Should().Contain("_upgradeState.IsCheckingWslcUpdate = true;");
        wslcBeforeInstall.Should().Contain("_upgradeState.IsCheckingWslcUpdate = false;");
        wslcBeforeInstall.Should().Contain("return;");
    }

    [Fact]
    public void UpgradeStateService_ShouldOwnTheDefaultStatusWording()
    {
        var service = AppSource.Read("Services/UpgradeStateService.cs");
        var xaml = AppSource.Read("Pages/SettingsPage.xaml");

        const string appDefault = "Use Check for updates to look for a newer WinContainers release.";
        const string wslcDefault = "Use Check for updates to look for a newer WSLC release.";

        service.Should().Contain($"DefaultAppUpdateStatus = \"{appDefault}\";");
        service.Should().Contain($"DefaultWslcUpdateStatus = \"{wslcDefault}\";");
        service.Should().Contain("private UpdateSectionState<UpdateInfo> _appSection = new(false, false, DefaultAppUpdateStatus, null);");
        service.Should().Contain("private UpdateSectionState<WslcUpdateInfo> _wslcSection = new(false, false, DefaultWslcUpdateStatus, null);");

        xaml.Should().Contain("x:Name=\"AppUpdateStatusText\"");
        xaml.Should().Contain("x:Name=\"WslcUpdateStatusText\"");
        xaml.Should().NotContain(appDefault, "the shared service is the single source of the default status text");
        xaml.Should().NotContain(wslcDefault, "the shared service is the single source of the default status text");
    }

    [Fact]
    public void Readme_ShouldDocumentUpgradeDownloadIndicatorAndInlineProgress()
    {
        var readme = TestSource.ReadRepository("README.md");
        var lower = readme.ToLowerInvariant();

        lower.Should().Contain("title-bar indicator");
        lower.Should().Contain("inline progress");
        lower.Should().Contain("determinate");
        lower.Should().Contain("indeterminate");
        lower.Should().Contain("update card");
        lower.Should().Contain("no cancel control");
        lower.Should().Contain("output pane");
    }
}

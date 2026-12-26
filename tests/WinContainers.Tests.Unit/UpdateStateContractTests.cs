using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class UpdateStateContractTests
{
    [Fact]
    public void UpdateStateService_ShouldBeRegisteredAsASingleton()
    {
        var source = AppSource.Read("App.xaml.cs");

        source.Should().Contain("services.AddSingleton<UpdateStateService>();");
        source.Should().NotContain("AddTransient<UpdateStateService>");
        source.Should().NotContain("AddScoped<UpdateStateService>");
    }

    [Fact]
    public void UpdateStateService_ShouldBeAThinUiDispatcherAdapterOverTheCoreCoordinator()
    {
        var source = AppSource.Read("Services/UpdateStateService.cs");

        source.Should().Contain("public sealed class UpdateStateService");
        source.Should().Contain("private readonly UpdateStateCoordinator<UpdateInfo, WslcUpdateInfo> _state =");
        source.Should().Contain("new(RunOnUiThread);");
        source.Should().Contain("public UpdateStateSnapshot Current => _state.Current;");
        source.Should().Contain("public event EventHandler? StateChanged");
        source.Should().Contain("add => _state.StateChanged += value;");
        source.Should().Contain("remove => _state.StateChanged -= value;");
        source.Should().Contain("public event EventHandler<string>? AnnouncementRequested");
        source.Should().Contain("add => _state.AnnouncementRequested += value;");
        source.Should().Contain("remove => _state.AnnouncementRequested -= value;");
        source.Should().Contain("_state.TryStartWinContainersUpdate(version, portable)");
        source.Should().Contain("_state.ReportWinContainersUpdateProgress(percent)");
        source.Should().Contain("_state.TryStartWslcUpdate(version)");
        source.Should().Contain("_state.ClearUpdateActivity(outcome)");

        source.Should().NotContain("public UpdateStateService(DispatcherQueue");
        source.Should().NotContain("private readonly DispatcherQueue");
        source.Should().NotContain("_dispatcher");

        var run = TestSource.ExtractMethod(source, "RunOnUiThread");
        run.Should().Contain("App.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread()");
        run.Should().Contain("dispatcher.HasThreadAccess");
        run.Should().Contain("dispatcher.TryEnqueue");
        run.Should().Contain("UpdateNotificationDispatch.Deliver(");
        run.Should().Contain("notification dropped");
    }

    [Fact]
    public void CoreUpdateModel_ShouldOwnStateWordingDefaultsAndNotificationPolicy()
    {
        var activity = TestSource.ReadRepository("src", "WinContainers.Core", "UpdateActivity.cs");
        var coordinator = TestSource.ReadRepository("src", "WinContainers.Core", "UpdateStateCoordinator.cs");
        var snapshot = TestSource.ReadRepository("src", "WinContainers.Core", "UpdateStateSnapshot.cs");
        var dispatch = TestSource.ReadRepository("src", "WinContainers.Core", "UpdateNotificationDispatch.cs");

        foreach (var source in new[] { activity, coordinator, snapshot, dispatch })
        {
            source.Should().Contain("namespace WinContainers.Core;");
            source.Should().NotContain("Microsoft.UI");
            source.Should().NotContain("Velopack");
            source.Should().NotContain("Windows.");
        }

        activity.Should().Contain("public sealed class UpdateActivity");
        activity.Should().Contain("Downloading WinContainers {Version} - {Percent}%");
        activity.Should().Contain("Downloading the portable update - {Percent}%. Close WinContainers and replace the portable folder when prompted.");
        activity.Should().Contain("Downloading WSLC {Version}...");
        activity.Should().Contain("ActivateToOpenUpdateSettingsHint = \"Activate to open update settings.\"");
        activity.Should().NotContain("\"Update cancelled.\"", "cancellation status wording is owned by SettingsViewModel; the Core fallback is kind-specific");
        activity.Should().Contain("Failed = 0");

        coordinator.Should().Contain("public sealed class UpdateStateCoordinator<TAppUpdate, TWslcUpdate>");
        coordinator.Should().Contain("DefaultAppUpdateStatus = \"Use Check for updates to look for a newer WinContainers release.\";");
        coordinator.Should().Contain("DefaultWslcUpdateStatus = \"Use Check for updates to look for a newer WSLC release.\";");
        coordinator.Should().Contain("lock (_gate)");
        coordinator.Should().Contain("Action<Action>? dispatch = null");
        coordinator.Should().Contain("_dispatch(() => StateChanged?.Invoke(this, EventArgs.Empty))");
        coordinator.Should().Contain("_dispatch(() => AnnouncementRequested?.Invoke(this, message))");

        snapshot.Should().Contain("public sealed record UpdateStateSnapshot");
        snapshot.Should().Contain("UpdateKind ActiveKind");
        snapshot.Should().Contain("int? ActivePercent");
        snapshot.Should().Contain("string? ActiveTooltip");
        snapshot.Should().Contain("string? ActiveAccessibleName");
        snapshot.Should().NotContain("UpgradeStatusText");
        snapshot.Should().Contain("public bool IsUpdateActive => ActiveKind != UpdateKind.None;");
        snapshot.Should().Contain("public bool IsUpdateIndeterminate => IsUpdateActive && ActivePercent is null;");

        dispatch.Should().Contain("public static class UpdateNotificationDispatch");
        dispatch.Should().Contain("if (hasThreadAccess || enqueue is null)");
        dispatch.Should().Contain("if (enqueue(action))");
        dispatch.Should().Contain("onDropped?.Invoke();");
    }

    [Fact]
    public void SettingsViewModel_ShouldReadAndWriteUpdateSectionStateThroughTheSharedService()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");

        source.Should().Contain("private readonly UpdateStateService _updateState;");
        source.Should().Contain("UpdateStateService updateStateService");
        source.Should().Contain("_updateState = updateStateService;");
        source.Should().Contain("public UpdateStateSnapshot UpdateState => _updateState.Current;");
        source.Should().Contain("public event EventHandler? UpdateStateChanged");
        source.Should().Contain("add => _updateState.StateChanged += value;");
        source.Should().Contain("remove => _updateState.StateChanged -= value;");

        source.Should().Contain("_updateState.IsCheckingAppUpdate = true;");
        source.Should().Contain("_updateState.IsCheckingAppUpdate = false;");
        source.Should().Contain("_updateState.AppUpdateAvailable = false;");
        source.Should().Contain("_updateState.AppUpdateAvailable = available;");
        source.Should().Contain("_updateState.AppUpdateStatus = status;");
        source.Should().Contain("_updateState.AvailableAppUpdate = update;");
        source.Should().Contain("_updateState.AvailableAppUpdate = null;");

        source.Should().Contain("_updateState.IsCheckingWslcUpdate = true;");
        source.Should().Contain("_updateState.IsCheckingWslcUpdate = false;");
        source.Should().Contain("_updateState.WslcUpdateAvailable = false;");
        source.Should().Contain("_updateState.WslcUpdateStatus = status;");
        source.Should().Contain("_updateState.AvailableWslcUpdate = update;");
        source.Should().Contain("_updateState.AvailableWslcUpdate = null;");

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
    public void SettingsViewModel_ShouldNotOwnDerivedUpdateWording()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");

        source.Should().NotContain("Downloading WinContainers");
        source.Should().NotContain("Downloading the portable update");
        source.Should().NotContain("Downloading WSLC");
        source.Should().NotContain("UpgradeOutcome");
        source.Should().NotContain("UpgradeKind");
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
        load.Should().NotContain("_updateState");
    }

    [Fact]
    public void SettingsViewModel_DeferAppUpdate_ShouldCaptureTheAvailableUpdateOnceAndUseTheVersionHelper()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var defer = TestSource.ExtractMethod(source, "DeferAppUpdate");

        defer.Should().Contain("var update = _updateState.AvailableAppUpdate;");
        defer.Should().Contain("if (update is null)");
        Regex.Matches(defer, @"_updateState\.AvailableAppUpdate").Count
            .Should().Be(1, "the pending update must be captured once before reading its version");
        defer.Should().Contain("settings.DeferredUpdateVersion = GetUpdateVersion(update);");

        var versionHelper = TestSource.ExtractMethod(source, "GetUpdateVersion");
        versionHelper.Should().Contain("update.TargetFullRelease.Version.ToString();");
        Regex.Matches(source, @"TargetFullRelease\.Version").Count
            .Should().Be(1, "Velopack version projection stays behind one helper");
    }

    [Fact]
    public void SettingsViewModel_TryStartFailures_ShouldNotLeaveCheckingFlagsStuck()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var install = TestSource.ExtractMethod(source, "InstallAppUpdateAsync");
        var installDownloadIndex = install.IndexOf("await UpdateService.DownloadAndApplyAsync(", StringComparison.Ordinal);
        installDownloadIndex.Should().BeGreaterThan(0);
        var installBeforeDownload = install[..installDownloadIndex];
        installBeforeDownload.Should().Contain("_updateState.IsCheckingAppUpdate = true;");
        installBeforeDownload.Should().Contain("if (!TryStartWinContainersUpdate(update, out var startError))");
        installBeforeDownload.Should().Contain("_updateState.IsCheckingAppUpdate = false;");
        installBeforeDownload.Should().Contain("return;");
        install.Should().Contain("_updateState.IsCheckingAppUpdate = false;");

        var winContainersStart = TestSource.ExtractMethod(source, "TryStartWinContainersUpdate");
        winContainersStart.Should().Contain("_updateState.TryStartWinContainersUpdate(GetUpdateVersion(update), IsPortable)");
        winContainersStart.Should().Contain("catch (ArgumentException)");
        winContainersStart.Should().Contain("catch (Exception ex)");
        winContainersStart.Should().Contain("startError = ex.Message;");

        var wslcUpdate = TestSource.ExtractMethod(source, "UpdateWslcAsync");
        var wslcInstallIndex = wslcUpdate.IndexOf("await _wslcUpdateService.InstallAsync(", StringComparison.Ordinal);
        wslcInstallIndex.Should().BeGreaterThan(0);
        var wslcBeforeInstall = wslcUpdate[..wslcInstallIndex];
        wslcBeforeInstall.Should().Contain("_updateState.IsCheckingWslcUpdate = true;");
        wslcBeforeInstall.Should().Contain("if (!TryStartWslcUpdate(update.Version, out var startError))");
        wslcBeforeInstall.Should().Contain("_updateState.IsCheckingWslcUpdate = false;");
        wslcBeforeInstall.Should().Contain("return;");

        var wslcStart = TestSource.ExtractMethod(source, "TryStartWslcUpdate");
        wslcStart.Should().Contain("_updateState.TryStartWslcUpdate(version)");
        wslcStart.Should().Contain("catch (ArgumentException)");
        wslcStart.Should().Contain("catch (Exception ex)");
        wslcStart.Should().Contain("startError = ex.Message;");
    }

    [Fact]
    public void DefaultStatusWording_ShouldLiveInTheCoreModelOnly()
    {
        var coordinator = TestSource.ReadRepository("src", "WinContainers.Core", "UpdateStateCoordinator.cs");
        var service = AppSource.Read("Services/UpdateStateService.cs");
        var xaml = AppSource.Read("Pages/SettingsPage.xaml");

        const string appDefault = "Use Check for updates to look for a newer WinContainers release.";
        const string wslcDefault = "Use Check for updates to look for a newer WSLC release.";

        coordinator.Should().Contain($"DefaultAppUpdateStatus = \"{appDefault}\";");
        coordinator.Should().Contain($"DefaultWslcUpdateStatus = \"{wslcDefault}\";");
        service.Should().NotContain(appDefault);
        service.Should().NotContain(wslcDefault);

        xaml.Should().Contain("x:Name=\"AppUpdateStatusText\"");
        xaml.Should().Contain("x:Name=\"WslcUpdateStatusText\"");
        xaml.Should().NotContain(appDefault, "the shared model is the single source of the default status text");
        xaml.Should().NotContain(wslcDefault, "the shared model is the single source of the default status text");
    }

    [Fact]
    public void Readme_ShouldDocumentUpdateDownloadIndicatorAndInlineProgress()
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

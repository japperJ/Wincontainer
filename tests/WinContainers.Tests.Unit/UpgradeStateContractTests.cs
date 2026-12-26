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
    public void UpgradeStateService_ShouldWrapTheCoreModelAndNotifyOnTheUiThread()
    {
        var source = AppSource.Read("Services/UpgradeStateService.cs");

        source.Should().Contain("public sealed class UpgradeStateService");
        source.Should().Contain("UpgradeActivity");
        source.Should().Contain("event EventHandler? StateChanged");
        source.Should().Contain("DispatcherQueue.GetForCurrentThread() ?? App.DispatcherQueue");
        source.Should().Contain("HasThreadAccess");
        source.Should().Contain("TryEnqueue");
        source.Should().Contain("TryStartWinContainersUpgrade");
        source.Should().Contain("TryStartWslcUpgrade");
        source.Should().Contain("ReportWinContainersUpgradeProgress");
        source.Should().Contain("ClearUpgradeActivity");
        source.Should().Contain("IsUpgradeActive");
        source.Should().Contain("IsBusy");
        source.Should().Contain("UpgradeStatusText");
        source.Should().Contain("UpgradeTooltip");
        source.Should().Contain("UpgradeAccessibleName");
    }

    [Fact]
    public void UpgradeActivity_ShouldBeAPureCoreModel()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Core/UpgradeActivity.cs"));
        var source = File.ReadAllText(path);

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

        source.Should().Contain("get => _upgradeState.IsCheckingAppUpdate;");
        source.Should().Contain("get => _upgradeState.AppUpdateAvailable;");
        source.Should().Contain("get => _upgradeState.AppUpdateStatus;");
        source.Should().Contain("private set => _upgradeState.IsCheckingAppUpdate = value;");
        source.Should().Contain("private set => _upgradeState.AppUpdateAvailable = value;");
        source.Should().Contain("private set => _upgradeState.AppUpdateStatus = value;");

        source.Should().Contain("get => _upgradeState.IsCheckingWslcUpdate;");
        source.Should().Contain("get => _upgradeState.WslcUpdateAvailable;");
        source.Should().Contain("get => _upgradeState.WslcUpdateStatus;");
        source.Should().Contain("private set => _upgradeState.IsCheckingWslcUpdate = value;");
        source.Should().Contain("private set => _upgradeState.WslcUpdateAvailable = value;");
        source.Should().Contain("private set => _upgradeState.WslcUpdateStatus = value;");

        source.Should().Contain("_upgradeState.AvailableAppUpdate");
        source.Should().Contain("_upgradeState.AvailableWslcUpdate");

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

        var install = ExtractMethod(source, "InstallAppUpdateAsync");
        install.Should().Contain("_upgradeState.AvailableAppUpdate");
        install.Should().Contain("_upgradeState.TryStartWinContainersUpgrade(");
        install.Should().Contain("_upgradeState.ClearUpgradeActivity();");
        var installStartIndex = install.IndexOf("_upgradeState.TryStartWinContainersUpgrade(", StringComparison.Ordinal);
        var installDownloadIndex = install.IndexOf("await UpdateService.DownloadAndApplyAsync(", StringComparison.Ordinal);
        installStartIndex.Should().BeGreaterThanOrEqualTo(0);
        installDownloadIndex.Should().BeGreaterThan(installStartIndex, "the active indicator starts before the download");
        var installFinallyIndex = install.IndexOf("finally", StringComparison.Ordinal);
        installFinallyIndex.Should().BeGreaterThan(installDownloadIndex);
        install[installFinallyIndex..].Should().Contain("_upgradeState.ClearUpgradeActivity();");

        var wslcUpdate = ExtractMethod(source, "UpdateWslcAsync");
        wslcUpdate.Should().Contain("_upgradeState.AvailableWslcUpdate");
        wslcUpdate.Should().Contain("_upgradeState.TryStartWslcUpgrade(");
        wslcUpdate.Should().Contain("_upgradeState.ClearUpgradeActivity();");
        var wslcStartIndex = wslcUpdate.IndexOf("_upgradeState.TryStartWslcUpgrade(", StringComparison.Ordinal);
        var wslcInstallIndex = wslcUpdate.IndexOf("await _wslcUpdateService.InstallAsync(", StringComparison.Ordinal);
        wslcStartIndex.Should().BeGreaterThanOrEqualTo(0);
        wslcInstallIndex.Should().BeGreaterThan(wslcStartIndex, "the active indicator starts before the elevated installer call");
        var wslcFinallyIndex = wslcUpdate.IndexOf("finally", StringComparison.Ordinal);
        wslcFinallyIndex.Should().BeGreaterThan(wslcInstallIndex);
        wslcUpdate[wslcFinallyIndex..].Should().Contain("_upgradeState.ClearUpgradeActivity();");
    }

    [Fact]
    public void SettingsViewModel_LoadAsync_ShouldNotResetSharedUpdateState()
    {
        var source = AppSource.Read("ViewModels/SettingsViewModel.cs");
        var load = ExtractMethod(source, "LoadAsync");

        load.Should().NotContain("AppUpdateStatus");
        load.Should().NotContain("WslcUpdateStatus");
        load.Should().NotContain("AppUpdateAvailable");
        load.Should().NotContain("WslcUpdateAvailable");
        load.Should().NotContain("IsCheckingAppUpdate");
        load.Should().NotContain("IsCheckingWslcUpdate");
        load.Should().NotContain("_upgradeState");
    }

    [Fact]
    public void UpgradeStateService_ShouldPreserveExistingDefaultStatusWording()
    {
        var service = AppSource.Read("Services/UpgradeStateService.cs");
        var xaml = AppSource.Read("Pages/SettingsPage.xaml");

        const string appDefault = "Use Check for updates to look for a newer WinContainers release.";
        const string wslcDefault = "Use Check for updates to look for a newer WSLC release.";

        service.Should().Contain(appDefault);
        service.Should().Contain(wslcDefault);
        xaml.Should().Contain(appDefault);
        xaml.Should().Contain(wslcDefault);
        Regex.IsMatch(service, @"DefaultAppUpdateStatus\s*=").Should().BeTrue();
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

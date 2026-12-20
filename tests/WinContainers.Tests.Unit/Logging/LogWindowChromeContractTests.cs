using FluentAssertions;

namespace WinContainers.Tests.Unit.Logging;

/// <summary>
/// Source-contract guards for the Log Window controls and chrome (ticket #220). The WinUI App
/// project cannot be referenced from the unit tests, so its wiring is asserted by reading the
/// source, following the convention of <c>LogWindowContractTests</c>.
/// </summary>
public sealed class LogWindowChromeContractTests
{

    private static string LogWindowXaml() => AppSource.Read("LogWindow.xaml");

    private static string LogWindowSource() => AppSource.Read("LogWindow.xaml.cs");

    private static string ViewModelSource() =>
        AppSource.Read("ViewModels/LogSessionViewModel.cs");

    [Fact]
    public void LogWindow_ShouldOfferTheReadingControls()
    {
        var xaml = LogWindowXaml();

        xaml.Should().Contain("PauseResumeButton");
        xaml.Should().Contain("WrapToggle");
        xaml.Should().Contain("CopyButton");
        xaml.Should().Contain("ClearButton");
        xaml.Should().Contain("AlwaysOnTopToggle");
        xaml.Should().Contain("ReattachButton");
        xaml.Should().Contain("SourcePicker");
        xaml.Should().Contain("LevelFilter");
        xaml.Should().Contain("RemovedBanner");
    }

    [Fact]
    public void LogWindow_ShouldToggleAlwaysOnTopThroughThePresenter()
    {
        var source = LogWindowSource();

        source.Should().Contain("OverlappedPresenter");
        source.Should().Contain("IsAlwaysOnTop");
        source.Should().Contain("AlwaysOnTopToggle_Click");
    }

    [Fact]
    public void LogWindow_ShouldRememberGeometryPerSourceAndRestoreIt()
    {
        var source = LogWindowSource();

        source.Should().Contain("LogViewPreferencesStore");
        source.Should().Contain("LogWindowPlacement.EnsureVisible");
        source.Should().Contain("MoveAndResize");
        source.Should().Contain("AppWindow.Changed");
        source.Should().Contain("SaveGeometry");
        source.Should().Contain("_settingsService.Save(");
    }

    [Fact]
    public void LogWindow_ShouldPauseAutoScrollOnManualScroll()
    {
        var source = LogWindowSource();

        source.Should().Contain("ViewChanged");
        source.Should().Contain("LogTailState");
        source.Should().Contain("NotifyScrolled");
        source.Should().Contain("ChangeView");
    }

    [Fact]
    public void ViewModel_ShouldExposePauseWrapCopyClearAndRemoval()
    {
        var source = ViewModelSource();

        source.Should().Contain("TogglePause");
        source.Should().Contain("ToggleWrap");
        source.Should().Contain("public string CopyText");
        source.Should().Contain("public void Clear()");
        source.Should().Contain("IsRemoved");
        source.Should().Contain("IsDetached");
        source.Should().Contain("ScrollToEndRequested");
    }

    [Fact]
    public void ViewModel_ShouldProjectTheOutputServiceForOutputSources()
    {
        var source = ViewModelSource();

        source.Should().Contain("IOutputService");
        source.Should().Contain("OutputWritten");
        source.Should().Contain("LevelFilter");
        source.Should().Contain("_output.Clear()");
    }

    [Fact]
    public void AppSettings_ShouldPersistPerSourcePreferences()
    {
        var source = AppSource.Read("Services/AppSettings.cs");

        source.Should().Contain("LogViewPreferencesBySource");
    }

    [Fact]
    public void App_ShouldRegisterTheLogWindowTrackerAsASingleton()
    {
        var source = AppSource.Read("App.xaml.cs");

        source.Should().Contain("AddSingleton<LogWindowTracker>");
    }

    [Fact]
    public void OutputPane_ShouldOfferPopOutAndReattach()
    {
        var xaml = AppSource.Read("MainWindow.xaml");

        xaml.Should().Contain("PopOutOutputButton");
        xaml.Should().Contain("ReattachOutputButton");
    }

    [Fact]
    public void LogsTab_ShouldShowDetachedAndReattach()
    {
        var xaml = AppSource.Read("Pages/ContainerDetailPage.xaml");

        xaml.Should().Contain("ReattachLogsButton");
        xaml.Should().Contain("DetachedLogsText");
    }
}

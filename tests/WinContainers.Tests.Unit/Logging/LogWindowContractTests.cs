using FluentAssertions;

namespace WinContainers.Tests.Unit.Logging;

/// <summary>
/// Source-contract guards for the minimal Log Window wiring. The WinUI App project cannot be
/// referenced from the unit tests, so its window management is asserted by reading the source,
/// following the convention of <c>LogsTabSessionContractTests</c> and <c>OutputServiceTests</c>.
/// </summary>
public sealed class LogWindowContractTests
{

    private static string LogWindowManagerSource() =>
        AppSource.Read("Services/LogWindowManager.cs");

    private static string LogWindowSource() =>
        AppSource.Read("LogWindow.xaml.cs");

    private static string LogWindowXaml() =>
        AppSource.Read("LogWindow.xaml");

    private static string MainWindowSource() =>
        AppSource.Read("MainWindow.xaml.cs");

    private static string DetailPageSource() =>
        AppSource.Read("Pages/ContainerDetailPage.xaml.cs");

    private static string DetailPageXaml() =>
        AppSource.Read("Pages/ContainerDetailPage.xaml");

    [Fact]
    public void LogWindowManager_ShouldTrackOneWindowPerLogSource()
    {
        var source = LogWindowManagerSource();

        source.Should().Contain("LogWindowTracker");
        source.Should().Contain("Dictionary<LogSource, LogWindow>");
        source.Should().Contain("public LogWindow? Open(");
        source.Should().Contain("TryRegister(");
        source.Should().Contain("HandleClosed(");
        source.Should().Contain("HasOpenWindows");
        source.Should().Contain("LastWindowClosed");
    }

    [Fact]
    public void LogWindowManager_ShouldFocusAnExistingWindowInsteadOfDuplicatingIt()
    {
        var source = LogWindowManagerSource();

        source.Should().Contain("_windows.TryGetValue(");
        source.Should().Contain(".Activate()");
    }

    [Fact]
    public void LogWindow_ShouldMirrorTheSharedSessionAndDetachOnClose()
    {
        var source = LogWindowSource();

        source.Should().Contain("ViewModel.Attach(source)");
        source.Should().Contain("ViewModel.Detach()");
        source.Should().Contain("Closed +=");
        source.Should().Contain("HandleClosed(Source)");
    }

    [Fact]
    public void LogWindow_ShouldBeATopLevelWindowWithItsOwnTaskbarIdentity()
    {
        var xaml = LogWindowXaml();
        var source = LogWindowSource();

        xaml.Should().Contain("<Window");
        xaml.Should().Contain("x:Class=\"WinContainers_App.LogWindow\"");
        xaml.Should().Contain("ViewModel.Text");
        xaml.Should().Contain("ViewModel.StatusText");

        source.Should().Contain("Title =");
        source.Should().Contain("AppWindow.SetIcon(");
    }

    [Fact]
    public void MainWindow_ShouldHideInsteadOfClosingWhileALogWindowIsOpen()
    {
        var source = MainWindowSource();
        var closingStart = source.IndexOf("AppWindow.Closing", StringComparison.Ordinal);
        closingStart.Should().BeGreaterThanOrEqualTo(0);
        var closingEnd = source.IndexOf("TrayService.ShowWindowRequested", closingStart, StringComparison.Ordinal);
        closingEnd.Should().BeGreaterThan(closingStart);
        var closing = source.Substring(closingStart, closingEnd - closingStart);

        closing.Should().Contain("DecideMainWindowClose()");
        closing.Should().Contain("MainWindowCloseAction.Hide");
        closing.Should().Contain("args.Cancel = true;");
        closing.Should().Contain("AppWindow.Hide();");
        closing.IndexOf("AppWindow.Hide();", StringComparison.Ordinal)
            .Should().BeLessThan(closing.IndexOf("TrayService.Stop();", StringComparison.Ordinal));
    }

    [Fact]
    public void MainWindow_ShouldResumeExitRulesWhenTheLastLogWindowCloses()
    {
        var source = MainWindowSource();

        source.Should().Contain("LastWindowClosed +=");
        source.Should().Contain("AppWindow.IsVisible");
        source.Should().Contain("Application.Current.Exit()");
    }

    [Fact]
    public void LogsTab_ShouldOfferPopOutForTheCurrentContainer()
    {
        var xaml = DetailPageXaml();
        var source = DetailPageSource();

        xaml.Should().Contain("PopOutLogsButton");
        xaml.Should().Contain("PopOutLogsButton_Click");

        source.Should().Contain("PopOutLogsButton_Click");
        source.Should().Contain("LogSource.Container(");
        source.Should().Contain(".Open(");
    }

    [Fact]
    public void LogWindow_ShouldRefreshSourceChoicesAndShowMainWindowOnReattach()
    {
        var xaml = LogWindowXaml();
        var source = LogWindowSource();

        xaml.Should().Contain("DropDownOpened=\"SourcePicker_DropDownOpened\"");
        source.Should().Contain("SourcePicker_DropDownOpened");
        source.Should().Contain("MainWindow.Instance?.ShowAndActivate()");
    }

    [Fact]
    public void App_ShouldRegisterTheLogWindowManagerAsASingleton()
    {
        var source = AppSource.Read("App.xaml.cs");

        source.Should().Contain("AddSingleton<LogWindowManager>");
    }
}

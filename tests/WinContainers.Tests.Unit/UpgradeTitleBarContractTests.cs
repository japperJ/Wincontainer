using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class UpgradeTitleBarContractTests
{
    [Fact]
    public void TitleBarXaml_ShouldContainRightAlignedCollapsedUpgradeIndicatorBeforeCaptionInset()
    {
        var xaml = AppSource.Read("MainWindow.xaml");
        var titleBarStart = xaml.IndexOf("x:Name=\"TitleBar\"", StringComparison.Ordinal);
        var titleBarEnd = xaml.IndexOf("</Grid>", titleBarStart, StringComparison.Ordinal);
        var titleBar = xaml[titleBarStart..titleBarEnd];

        titleBar.Should().Contain("x:Name=\"UpgradeIndicatorButton\"");
        titleBar.Should().Contain("Visibility=\"Collapsed\"");
        titleBar.Should().Contain("Click=\"UpgradeIndicatorButton_Click\"");
        titleBar.Should().Contain("AutomationProperties.AutomationId=\"UpgradeDownloadIndicator\"");
        titleBar.Should().Contain("Glyph=\"&#xE896;\"");
        titleBar.Should().Contain("<ProgressRing x:Name=\"UpgradeIndicatorProgressRing\"");
        titleBar.Should().Contain("<TextBlock x:Name=\"UpgradeIndicatorPercentText\"");

        var progressRing = TestSource.ExtractXamlElement(xaml, "UpgradeIndicatorProgressRing");
        progressRing.Should().Contain("AutomationProperties.Name=\"Update download progress\"");
        progressRing.Should().Contain("AutomationProperties.AutomationId=\"UpgradeIndicatorProgressRing\"");

        var indicatorIndex = titleBar.IndexOf("x:Name=\"UpgradeIndicatorButton\"", StringComparison.Ordinal);
        indicatorIndex.Should().BeGreaterThanOrEqualTo(0);

        var columnsStart = titleBar.IndexOf("<Grid.ColumnDefinitions>", StringComparison.Ordinal);
        var columnsEnd = titleBar.IndexOf("</Grid.ColumnDefinitions>", columnsStart, StringComparison.Ordinal);
        columnsStart.Should().BeGreaterThanOrEqualTo(0);
        columnsEnd.Should().BeGreaterThan(columnsStart);
        var columns = titleBar[columnsStart..columnsEnd];
        var autoColumnIndex = columns.IndexOf("<ColumnDefinition Width=\"Auto\"", StringComparison.Ordinal);
        var rightPaddingIndex = columns.IndexOf("x:Name=\"RightPaddingColumn\"", StringComparison.Ordinal);
        autoColumnIndex.Should().BeGreaterThanOrEqualTo(0);
        rightPaddingIndex.Should().BeGreaterThan(autoColumnIndex, "the caption-button inset column sits to the right of the indicator column");

        var buttonStart = titleBar.LastIndexOf("<Button", indicatorIndex, StringComparison.Ordinal);
        var buttonEnd = titleBar.IndexOf("</Button>", indicatorIndex, StringComparison.Ordinal);
        var button = titleBar[buttonStart..(buttonEnd + "</Button>".Length)];
        button.Should().Contain("Grid.Column=\"1\"");
        button.Should().Contain("HorizontalAlignment=\"Right\"");
        button.Should().Contain("VerticalAlignment=\"Center\"");
        button.Should().Contain("AutomationProperties.Name=");
        button.Should().NotContain("LiveSetting", "the button name updates every percent tick and must not be a live region");
        button.Should().NotContain("ToolTipService.ToolTip=", "the tooltip is wired dynamically from the shared status text");

        xaml.Should().Contain("Text=\"{x:Bind Title, Mode=OneWay}\"");
        xaml.Should().NotContain("<TextBlock Text=\"WinContainers\"");
    }

    [Fact]
    public void MainWindowXaml_ShouldProvidePoliteLiveRegionSeparateFromUpgradeIndicator()
    {
        var xaml = AppSource.Read("MainWindow.xaml");
        var liveStart = xaml.IndexOf("x:Name=\"UpgradeAnnouncementText\"", StringComparison.Ordinal);
        liveStart.Should().BeGreaterThanOrEqualTo(0, "screen-reader announcements use a dedicated live region");
        var liveElementStart = xaml.LastIndexOf("<TextBlock", liveStart, StringComparison.Ordinal);
        var liveElementEnd = xaml.IndexOf("/>", liveStart, StringComparison.Ordinal);
        var liveElement = xaml[liveElementStart..(liveElementEnd + 2)];

        liveElement.Should().Contain("AutomationProperties.LiveSetting=\"Polite\"");
        liveElement.Should().Contain("Opacity=\"0\"");
        liveElement.Should().Contain("IsHitTestVisible=\"False\"");
        liveElement.Should().NotContain("Grid.Column=\"1\"");
        Regex.Matches(xaml, "AutomationProperties\\.LiveSetting=\"Polite\"").Count
            .Should().Be(1, "only the dedicated announcement element is a live region");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldConsumeSharedUpgradeStateAndUpdateIndicatorLive()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        source.Should().Contain("using Microsoft.UI.Input;");
        source.Should().Contain("private readonly UpgradeStateService _upgradeState;");
        source.Should().Contain("_upgradeState = App.Services.GetRequiredService<UpgradeStateService>();");
        source.Should().Contain("_upgradeState.StateChanged += OnUpgradeStateChanged;");
        source.Should().Contain("_upgradeState.AnnouncementRequested += OnUpgradeAnnouncement;");
        source.Should().Contain("TitleBar.Loaded += TitleBar_Loaded;");
        source.Should().Contain("TitleBar.SizeChanged += TitleBar_SizeChanged;");
        source.Should().Contain("UpgradeIndicatorButton.SizeChanged += UpgradeIndicatorButton_SizeChanged;");

        var stateChanged = TestSource.ExtractMethod(source, "OnUpgradeStateChanged");
        stateChanged.Should().Contain("UpdateUpgradeIndicator();");

        var update = TestSource.ExtractMethod(source, "UpdateUpgradeIndicator");
        update.Should().Contain("var state = _upgradeState.Current;");
        Regex.Matches(update, @"_upgradeState\.Current").Count
            .Should().Be(1, "the indicator projects one coherent snapshot");
        update.Should().Contain("var isActive = state.IsUpgradeActive;");
        update.Should().Contain("UpgradeIndicatorButton.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;");
        update.Should().Contain("var isIndeterminate = state.IsUpgradeIndeterminate;");
        update.Should().Contain("var percent = state.UpgradePercent ?? 0;");
        update.Should().Contain("UpgradeIndicatorProgressRing.IsActive = true;");
        update.Should().Contain("UpgradeIndicatorProgressRing.IsIndeterminate = isIndeterminate;");
        update.Should().Contain("UpgradeIndicatorProgressRing.Value = percent;");
        update.Should().Contain("UpgradeIndicatorPercentText.Text = isIndeterminate ? string.Empty : $\"{percent}%\";");
        update.Should().Contain("UpgradeIndicatorPercentText.Visibility = isIndeterminate ? Visibility.Collapsed : Visibility.Visible;");
        update.Should().Contain("ToolTipService.SetToolTip(UpgradeIndicatorButton, state.UpgradeTooltip);");
        update.Should().Contain("AutomationProperties.SetName(UpgradeIndicatorButton, state.UpgradeAccessibleName);");
        update.Should().Contain("AutomationProperties.SetName(UpgradeIndicatorButton, IdleIndicatorAutomationName);");
        update.Should().NotContain("UpgradeStatusText");
        update.Should().NotContain("Update download in progress");
        update.Should().Contain("UpdateUpgradePassthroughRegions();");
        update.Should().Contain("DispatcherQueue.TryEnqueue(UpdateUpgradePassthroughRegions);");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldSyncNonClientPassthroughRegionsOnLoadResizeDpiAndVisibility()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        source.Should().Contain("private InputNonClientPointerSource? _nonClientPointerSource;");
        source.Should().Contain("private RectInt32? _upgradePassthroughRect;");
        source.Should().Contain("InputNonClientPointerSource.GetForWindowId(AppWindow.Id)");
        source.Should().Contain("NonClientRegionKind.Passthrough");

        var regions = TestSource.ExtractMethod(source, "UpdateUpgradePassthroughRegions");
        regions.Should().Contain("var nextRect = ComputeUpgradePassthroughRect();");
        regions.Should().Contain("_nonClientPointerSource.GetRegionRects(NonClientRegionKind.Passthrough)");
        regions.Should().Contain("_upgradePassthroughRect is { } previous && SameRect(existingRect, previous)");
        regions.Should().Contain("_upgradePassthroughRect = nextRect;");
        regions.Should().Contain("ClearRegionRects(NonClientRegionKind.Passthrough)");
        regions.Should().Contain("SetRegionRects(NonClientRegionKind.Passthrough");
        regions.Should().Contain("SameRect(");

        var compute = TestSource.ExtractMethod(source, "ComputeUpgradePassthroughRect");
        compute.Should().Contain("UpgradeIndicatorButton.Visibility != Visibility.Visible");
        compute.Should().Contain("UpgradeIndicatorButton.XamlRoot");
        compute.Should().Contain("xamlRoot.RasterizationScale");
        compute.Should().Contain("!double.IsFinite(scale) || scale <= 0");
        compute.Should().Contain("return null;");
        compute.Should().Contain("UpgradeIndicatorButton.TransformToVisual(null)");
        compute.Should().Contain("new RectInt32");
        compute.Should().Contain("bounds.X * scale");
        compute.Should().Contain("bounds.Width * scale");

        var layout = TestSource.ExtractMethod(source, "UpdateTitleBarLayout");
        layout.Should().Contain("TitleBar.XamlRoot");
        layout.Should().Contain("RightPaddingColumn.Width");
        layout.Should().Contain("AppWindow.TitleBar.RightInset / scale");

        var loaded = TestSource.ExtractMethod(source, "TitleBar_Loaded");
        loaded.Should().Contain("Changed += TitleBar_XamlRoot_Changed;");
        loaded.Should().Contain("UpdateTitleBarLayout();");
        loaded.Should().Contain("UpdateUpgradePassthroughRegions();");

        var sizeChanged = TestSource.ExtractMethod(source, "TitleBar_SizeChanged");
        sizeChanged.Should().Contain("UpdateTitleBarLayout();");
        sizeChanged.Should().Contain("UpdateUpgradePassthroughRegions();");

        var xamlRootChanged = TestSource.ExtractMethod(source, "TitleBar_XamlRoot_Changed");
        xamlRootChanged.Should().Contain("UpdateTitleBarLayout();");
        xamlRootChanged.Should().Contain("UpdateUpgradePassthroughRegions();");

        var indicatorSizeChanged = TestSource.ExtractMethod(source, "UpgradeIndicatorButton_SizeChanged");
        indicatorSizeChanged.Should().Contain("UpdateUpgradePassthroughRegions();");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldActivateIndicatorToSelectedSettingsAndScrollUpdatesIntoView()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        var click = TestSource.ExtractMethod(source, "UpgradeIndicatorButton_Click");
        click.Should().Contain("OpenUpdateSettings();");

        var open = TestSource.ExtractMethod(source, "OpenUpdateSettings");
        open.Should().Contain("RootNavigation.Visibility = Visibility.Visible;");
        open.Should().Contain("RootNavigation.SelectedItem = RootNavigation.SettingsItem;");
        open.Should().Contain("if (RootFrame.Content is SettingsPage settingsPage)");
        open.Should().Contain("settingsPage.ScrollToUpdates();");
        open.Should().Contain("NavigateToPage(typeof(SettingsPage), SettingsPage.ScrollToUpdatesParameter);");
        open.Should().NotContain("_suppressSettingsSelectionNavigation");

        var navigateIndex = open.IndexOf("NavigateToPage(typeof(SettingsPage), SettingsPage.ScrollToUpdatesParameter);", StringComparison.Ordinal);
        var selectAfterNavigateIndex = open.LastIndexOf("RootNavigation.SelectedItem = RootNavigation.SettingsItem;", StringComparison.Ordinal);
        selectAfterNavigateIndex.Should().BeGreaterThan(
            navigateIndex,
            "selecting Settings after navigation avoids a second navigation while keeping the Settings entry selected");

        var selectionChanged = TestSource.ExtractMethod(source, "RootNavigation_SelectionChanged");
        selectionChanged.Should().NotContain("_suppressSettingsSelectionNavigation");
        selectionChanged.Should().Contain("if (args.IsSettingsSelected)");
        selectionChanged.Should().Contain("if (RootFrame.Content is SettingsPage)");
        selectionChanged.Should().Contain("NavigateTo(\"Settings\");");
    }

    [Fact]
    public void SettingsPage_ShouldAcceptScrollParameterAndBringUpdatesCardIntoViewAfterLoad()
    {
        var xaml = AppSource.Read("Pages/SettingsPage.xaml");
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");

        xaml.Should().Contain("<ScrollViewer>");
        xaml.Should().Contain("x:Name=\"UpdatesCard\"");

        codeBehind.Should().Contain("public const string ScrollToUpdatesParameter =");
        var onNavigatedTo = TestSource.ExtractMethod(codeBehind, "OnNavigatedTo");
        onNavigatedTo.Should().Contain("e.Parameter as string");
        onNavigatedTo.Should().Contain("ScrollToUpdatesParameter");

        var scroll = TestSource.ExtractMethod(codeBehind, "ScrollToUpdates");
        scroll.Should().Contain("if (!IsLoaded || _isLoading)");
        scroll.Should().Contain("_scrollToUpdatesOnLoad = true;");
        scroll.Should().Contain("UpdatesCard.StartBringIntoView();");

        var loaded = TestSource.ExtractMethod(codeBehind, "SettingsPage_Loaded");
        loaded.Should().Contain("if (_scrollToUpdatesOnLoad && IsLoaded)");
        loaded.Should().Contain("ScrollToUpdates();");
        var loadIndex = loaded.IndexOf("await _viewModel.LoadAsync();", StringComparison.Ordinal);
        var scrollIndex = loaded.IndexOf("ScrollToUpdates();", StringComparison.Ordinal);
        scrollIndex.Should().BeGreaterThan(loadIndex, "the update card is scrolled into view after the page finishes loading");
    }

    [Fact]
    public void UpgradeAnnouncements_ShouldFireOnTransitionsOnlyNotOnPercentTicks()
    {
        var service = AppSource.Read("Services/UpgradeStateService.cs");
        var mainWindow = AppSource.Read("MainWindow.xaml.cs");

        service.Should().Contain("public event EventHandler<string>? AnnouncementRequested;");
        service.Should().Contain("private void RaiseAnnouncement(string? message)");
        service.Should().Contain("public void ClearUpgradeActivity(UpgradeOutcome outcome)");
        service.Should().Contain("UpgradeActivity.FinishedAnnouncement(kind, outcome)");
        service.Should().NotContain("StartsWith(\"Downloading");

        var startWinContainers = TestSource.ExtractMethod(service, "TryStartWinContainersUpgrade");
        startWinContainers.Should().Contain("RaiseAnnouncement(");
        var startWslc = TestSource.ExtractMethod(service, "TryStartWslcUpgrade");
        startWslc.Should().Contain("RaiseAnnouncement(");
        var clear = TestSource.ExtractMethod(service, "ClearUpgradeActivity");
        clear.Should().Contain("RaiseAnnouncement(");
        var progress = TestSource.ExtractMethod(service, "ReportWinContainersUpgradeProgress");
        progress.Should().NotContain("RaiseAnnouncement");
        progress.Should().NotContain("AnnouncementRequested");
        progress.Should().Contain("RaiseStateChanged();");

        var handler = TestSource.ExtractMethod(mainWindow, "OnUpgradeAnnouncement");
        var clearIndex = handler.IndexOf("UpgradeAnnouncementText.Text = string.Empty;", StringComparison.Ordinal);
        var setIndex = handler.IndexOf("UpgradeAnnouncementText.Text = message;", StringComparison.Ordinal);
        clearIndex.Should().BeGreaterThanOrEqualTo(0);
        setIndex.Should().BeGreaterThan(clearIndex, "repeating the same announcement must re-trigger the live region");
        var stateChanged = TestSource.ExtractMethod(mainWindow, "OnUpgradeStateChanged");
        stateChanged.Should().NotContain("UpgradeAnnouncementText");
        stateChanged.Should().NotContain("Announcement");
        mainWindow.Should().Contain("_upgradeState.AnnouncementRequested += OnUpgradeAnnouncement;");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldDetachSingletonAndRootSubscriptionsOnClosed()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        source.Should().Contain("Closed += OnMainWindowClosed;");
        var closed = TestSource.ExtractMethod(source, "OnMainWindowClosed");
        closed.Should().Contain("private void OnMainWindowClosed(object sender, WindowEventArgs args)");
        closed.Should().Contain("_upgradeState.StateChanged -= OnUpgradeStateChanged;");
        closed.Should().Contain("_upgradeState.AnnouncementRequested -= OnUpgradeAnnouncement;");
        closed.Should().Contain("_settingsService.SettingsSaved -= OnSettingsSaved;");
        closed.Should().Contain("_output.OutputWritten -= OnOutputWritten;");
        closed.Should().Contain("_output.OutputCleared -= OnOutputCleared;");
        closed.Should().Contain("_titleBarXamlRoot.Changed -= TitleBar_XamlRoot_Changed;");
    }
}

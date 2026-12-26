using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class UpdateTitleBarContractTests
{
    [Fact]
    public void TitleBarXaml_ShouldContainRightAlignedCollapsedDownloadIndicatorBeforeCaptionInset()
    {
        var xaml = AppSource.Read("MainWindow.xaml");
        var titleBarStart = xaml.IndexOf("x:Name=\"TitleBar\"", StringComparison.Ordinal);
        var titleBarEnd = xaml.IndexOf("</Grid>", titleBarStart, StringComparison.Ordinal);
        var titleBar = xaml[titleBarStart..titleBarEnd];

        titleBar.Should().Contain("x:Name=\"DownloadIndicatorButton\"");
        titleBar.Should().Contain("Visibility=\"Collapsed\"");
        titleBar.Should().Contain("Click=\"DownloadIndicatorButton_Click\"");
        titleBar.Should().Contain("AutomationProperties.AutomationId=\"UpdateDownloadIndicator\"");
        titleBar.Should().Contain("Glyph=\"&#xE896;\"");
        titleBar.Should().Contain("<ProgressRing x:Name=\"DownloadIndicatorProgressRing\"");
        titleBar.Should().Contain("<TextBlock x:Name=\"DownloadIndicatorPercentText\"");

        var progressRing = TestSource.ExtractXamlOpeningTag(xaml, "DownloadIndicatorProgressRing");
        progressRing.Should().Contain("AutomationProperties.Name=\"Update download progress\"");
        progressRing.Should().Contain("AutomationProperties.AutomationId=\"DownloadIndicatorProgressRing\"");

        var indicatorIndex = titleBar.IndexOf("x:Name=\"DownloadIndicatorButton\"", StringComparison.Ordinal);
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
        button.Should().Contain("IsTabStop=\"True\"");
        button.Should().Contain("AutomationProperties.Name=");
        button.Should().NotContain("LiveSetting", "the button name updates every percent tick and must not be a live region");
        button.Should().NotContain("ToolTipService.ToolTip=", "the tooltip is wired dynamically from the shared status text");

        xaml.Should().Contain("Text=\"{x:Bind Title, Mode=OneWay}\"");
        xaml.Should().NotContain("<TextBlock Text=\"WinContainers\"");
    }

    [Fact]
    public void MainWindowXaml_ShouldProvidePoliteLiveRegionSeparateFromDownloadIndicator()
    {
        var xaml = AppSource.Read("MainWindow.xaml");
        var liveStart = xaml.IndexOf("x:Name=\"UpdateAnnouncementText\"", StringComparison.Ordinal);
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
    public void MainWindowCodeBehind_ShouldConsumeSharedUpdateStateAndProjectDownloadIndicator()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        source.Should().Contain("using Microsoft.UI.Input;");
        source.Should().Contain("private readonly UpdateStateService _updateState;");
        source.Should().Contain("_updateState = App.Services.GetRequiredService<UpdateStateService>();");
        source.Should().Contain("_updateState.StateChanged += OnUpdateStateChanged;");
        source.Should().Contain("_updateState.AnnouncementRequested += OnUpdateAnnouncement;");
        source.Should().Contain("TitleBar.Loaded += TitleBar_Loaded;");
        source.Should().Contain("TitleBar.SizeChanged += TitleBar_SizeChanged;");
        source.Should().Contain("DownloadIndicatorButton.SizeChanged += DownloadIndicatorButton_SizeChanged;");

        var stateChanged = TestSource.ExtractMethod(source, "OnUpdateStateChanged");
        stateChanged.Should().Contain("UpdateDownloadIndicator();");

        var update = TestSource.ExtractMethod(source, "UpdateDownloadIndicator");
        update.Should().Contain("var state = _updateState.Current;");
        Regex.Matches(update, @"_updateState\.Current").Count
            .Should().Be(1, "the indicator projects one coherent snapshot");
        update.Should().Contain("var isActive = state.IsUpdateActive;");
        update.Should().Contain("DownloadIndicatorButton.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;");
        update.Should().Contain("var isIndeterminate = state.IsUpdateIndeterminate;");
        update.Should().Contain("var percent = state.ActivePercent ?? 0;");
        update.Should().Contain("DownloadIndicatorProgressRing.IsActive = true;");
        update.Should().Contain("DownloadIndicatorProgressRing.IsIndeterminate = isIndeterminate;");
        update.Should().Contain("DownloadIndicatorProgressRing.Value = percent;");
        update.Should().Contain("DownloadIndicatorPercentText.Text = isIndeterminate ? string.Empty : $\"{percent}%\";");
        update.Should().Contain("DownloadIndicatorPercentText.Visibility = isIndeterminate ? Visibility.Collapsed : Visibility.Visible;");
        update.Should().Contain("ToolTipService.SetToolTip(DownloadIndicatorButton, state.ActiveTooltip);");
        update.Should().Contain("AutomationProperties.SetName(DownloadIndicatorButton, state.ActiveAccessibleName);");
        update.Should().Contain("AutomationProperties.SetName(DownloadIndicatorButton, IdleIndicatorAutomationName);");
        update.Should().NotContain("Upgrade");
        update.Should().NotContain("ActiveStatusText");
        update.Should().Contain("UpdateDownloadIndicatorPassthrough();");
        update.Should().Contain("DispatcherQueue.TryEnqueue(UpdateDownloadIndicatorPassthrough);");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldSyncPassthroughRegionsThroughPureLayoutHelper()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        source.Should().Contain("private InputNonClientPointerSource? _nonClientPointerSource;");
        source.Should().Contain("private PassthroughRect? _downloadIndicatorPassthroughRect;");
        source.Should().Contain("InputNonClientPointerSource.GetForWindowId(AppWindow.Id)");
        source.Should().Contain("NonClientRegionKind.Passthrough");

        var regions = TestSource.ExtractMethod(source, "UpdateDownloadIndicatorPassthrough");
        regions.Should().Contain("_nonClientPointerSource.GetRegionRects(NonClientRegionKind.Passthrough)");
        regions.Should().Contain("DownloadIndicatorLayout.ReconcilePassthroughRegions(");
        regions.Should().Contain("_downloadIndicatorPassthroughRect = update.OwnedRect;");
        regions.Should().Contain("if (!update.Changed)");
        regions.Should().Contain("ClearRegionRects(NonClientRegionKind.Passthrough)");
        regions.Should().Contain("SetRegionRects(");
        regions.Should().Contain("new RectInt32");

        var compute = TestSource.ExtractMethod(source, "ComputeDownloadIndicatorPassthroughRect");
        compute.Should().Contain("DownloadIndicatorButton.Visibility != Visibility.Visible");
        compute.Should().Contain("DownloadIndicatorButton.XamlRoot");
        compute.Should().Contain("DownloadIndicatorButton.ActualWidth <= 0");
        compute.Should().Contain("DownloadIndicatorButton.ActualHeight <= 0");
        compute.Should().Contain("DownloadIndicatorButton.TransformToVisual(null)");
        compute.Should().Contain("DownloadIndicatorLayout.ComputePassthroughRect(");
        compute.Should().Contain("xamlRoot.RasterizationScale");

        var layout = TestSource.ExtractMethod(source, "UpdateTitleBarLayout");
        layout.Should().Contain("TitleBar.XamlRoot");
        layout.Should().Contain("DownloadIndicatorLayout.ComputeRightPaddingDip(");
        layout.Should().Contain("AppWindow.TitleBar.RightInset");
        layout.Should().Contain("RightPaddingColumn.Width");

        var loaded = TestSource.ExtractMethod(source, "TitleBar_Loaded");
        loaded.Should().Contain("Changed += TitleBar_XamlRoot_Changed;");
        loaded.Should().Contain("UpdateTitleBarLayout();");
        loaded.Should().Contain("UpdateDownloadIndicatorPassthrough();");

        var sizeChanged = TestSource.ExtractMethod(source, "TitleBar_SizeChanged");
        sizeChanged.Should().Contain("UpdateTitleBarLayout();");
        sizeChanged.Should().Contain("UpdateDownloadIndicatorPassthrough();");

        var xamlRootChanged = TestSource.ExtractMethod(source, "TitleBar_XamlRoot_Changed");
        xamlRootChanged.Should().Contain("UpdateTitleBarLayout();");
        xamlRootChanged.Should().Contain("UpdateDownloadIndicatorPassthrough();");

        var indicatorSizeChanged = TestSource.ExtractMethod(source, "DownloadIndicatorButton_SizeChanged");
        indicatorSizeChanged.Should().Contain("UpdateDownloadIndicatorPassthrough();");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldActivateIndicatorToSettingsAndScrollUpdates()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        var click = TestSource.ExtractMethod(source, "DownloadIndicatorButton_Click");
        click.Should().Contain("OpenUpdateSettings();");

        var open = TestSource.ExtractMethod(source, "OpenUpdateSettings");
        open.Should().Contain("if (RootFrame.Content is SettingsPage settingsPage)");
        open.Should().Contain("RootNavigation.Visibility = Visibility.Visible;");
        open.Should().Contain("RootNavigation.SelectedItem = RootNavigation.SettingsItem;");
        open.Should().Contain("settingsPage.ScrollToUpdates();");
        open.Should().Contain("NavigateTo(\"Settings\", SettingsPage.ScrollToUpdatesParameter);");
        open.Should().NotContain("NavigateToPage(typeof(SettingsPage)");
        open.Should().NotContain("_suppressSettingsSelectionNavigation");
        var navigateIndex = open.IndexOf("NavigateTo(\"Settings\", SettingsPage.ScrollToUpdatesParameter);", StringComparison.Ordinal);
        var selectAfterNavigateIndex = open.LastIndexOf("RootNavigation.SelectedItem = RootNavigation.SettingsItem;", StringComparison.Ordinal);
        selectAfterNavigateIndex.Should().BeGreaterThan(
            navigateIndex,
            "selecting Settings after shared navigation avoids a second navigation while keeping the Settings entry selected");

        var navigateTo = TestSource.ExtractMethod(source, "NavigateTo");
        navigateTo.Should().Contain("if (tag == \"Settings\")");
        navigateTo.Should().Contain("NavigateToSettings(parameter);");
        navigateTo.Should().Contain("NavigateFrame(tag,");
        navigateTo.Should().NotContain("_suppressSettingsSelectionNavigation");

        var navigateToSettings = TestSource.ExtractMethod(source, "NavigateToSettings");
        navigateToSettings.Should().Contain("RootNavigation.Visibility = Visibility.Visible;");
        navigateToSettings.Should().Contain("NavigateFrame(\"Settings\", () => RootFrame.Navigate(typeof(SettingsPage), parameter));");

        var navigateFrame = TestSource.ExtractMethod(source, "NavigateFrame");
        navigateFrame.Should().Contain("WinContainers-nav-error.log");
        navigateFrame.Should().Contain("NavigateTo({tag})");
        navigateFrame.Should().Contain("throw;");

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
    public void UpdateAnnouncements_ShouldFireOnTransitionsOnlyNotOnPercentTicks()
    {
        var coordinator = TestSource.ReadRepository("src", "WinContainers.Core", "UpdateStateCoordinator.cs");
        var service = AppSource.Read("Services/UpdateStateService.cs");
        var mainWindow = AppSource.Read("MainWindow.xaml.cs");

        service.Should().Contain("add => _state.AnnouncementRequested += value;");
        coordinator.Should().Contain("public event EventHandler<string>? AnnouncementRequested;");
        coordinator.Should().Contain("public void ClearUpdateActivity(UpdateOutcome outcome)");
        coordinator.Should().Contain("UpdateActivity.OutcomeAnnouncement(kind, outcome)");
        coordinator.Should().NotContain("StartsWith(\"Downloading");

        var progress = TestSource.ExtractMethod(coordinator, "ReportWinContainersUpdateProgress");
        progress.Should().NotContain("RaiseAnnouncement");
        progress.Should().NotContain("AnnouncementRequested");
        progress.Should().Contain("RaiseStateChanged();");

        var start = TestSource.ExtractMethod(coordinator, "TryStartActivity");
        start.Should().Contain("RaiseStateChanged();");
        start.Should().Contain("RaiseAnnouncement(announcement);");

        var clear = TestSource.ExtractMethod(coordinator, "ClearUpdateActivity");
        clear.Should().Contain("RaiseStateChanged();");
        clear.Should().Contain("RaiseAnnouncement(announcement);");
        clear.Should().Contain("_terminalStatusWritten");
        clear.Should().Contain("UpdateActivity.OutcomeAnnouncement(kind, outcome)");
        clear.Should().NotContain("_activity.StatusText");
        clear.Should().NotContain("terminalStatus ==");

        var handler = TestSource.ExtractMethod(mainWindow, "OnUpdateAnnouncement");
        var clearIndex = handler.IndexOf("UpdateAnnouncementText.Text = string.Empty;", StringComparison.Ordinal);
        var setIndex = handler.IndexOf("UpdateAnnouncementText.Text = message;", StringComparison.Ordinal);
        clearIndex.Should().BeGreaterThanOrEqualTo(0);
        setIndex.Should().BeGreaterThan(clearIndex, "repeating the same announcement must re-trigger the live region");

        var stateChanged = TestSource.ExtractMethod(mainWindow, "OnUpdateStateChanged");
        stateChanged.Should().NotContain("UpdateAnnouncementText");
        stateChanged.Should().NotContain("Announcement");
        mainWindow.Should().Contain("_updateState.AnnouncementRequested += OnUpdateAnnouncement;");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldDetachSingletonAndRootSubscriptionsOnClosed()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        source.Should().Contain("Closed += OnMainWindowClosed;");
        var closed = TestSource.ExtractMethod(source, "OnMainWindowClosed");
        closed.Should().Contain("private void OnMainWindowClosed(object sender, WindowEventArgs args)");
        closed.Should().Contain("_updateState.StateChanged -= OnUpdateStateChanged;");
        closed.Should().Contain("_updateState.AnnouncementRequested -= OnUpdateAnnouncement;");
        closed.Should().Contain("_settingsService.SettingsSaved -= OnSettingsSaved;");
        closed.Should().Contain("_output.OutputWritten -= OnOutputWritten;");
        closed.Should().Contain("_output.OutputCleared -= OnOutputCleared;");
        closed.Should().Contain("_titleBarXamlRoot.Changed -= TitleBar_XamlRoot_Changed;");
    }
}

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
        titleBar.Should().Contain("<FontIcon x:Name=\"UpgradeIndicatorGlyph\"");
        titleBar.Should().Contain("Glyph=\"&#xE896;\"");
        titleBar.Should().Contain("<ProgressRing x:Name=\"UpgradeIndicatorProgressRing\"");
        titleBar.Should().Contain("<TextBlock x:Name=\"UpgradeIndicatorPercentText\"");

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

        var stateChanged = ExtractMethod(source, "OnUpgradeStateChanged");
        stateChanged.Should().Contain("UpdateUpgradeIndicator();");

        var update = ExtractMethod(source, "UpdateUpgradeIndicator");
        update.Should().Contain("_upgradeState.IsUpgradeActive");
        update.Should().Contain("UpgradeIndicatorButton.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;");
        update.Should().Contain("_upgradeState.IsUpgradeIndeterminate");
        update.Should().Contain("_upgradeState.UpgradePercent");
        update.Should().Contain("_upgradeState.UpgradeTooltip");
        update.Should().Contain("_upgradeState.UpgradeAccessibleName");
        update.Should().Contain("UpgradeIndicatorProgressRing.IsActive = true;");
        update.Should().Contain("UpgradeIndicatorProgressRing.IsIndeterminate = isIndeterminate;");
        update.Should().Contain("UpgradeIndicatorProgressRing.Value = percent;");
        update.Should().Contain("UpgradeIndicatorPercentText.Text = isIndeterminate ? string.Empty : $\"{percent}%\";");
        update.Should().Contain("UpgradeIndicatorPercentText.Visibility = isIndeterminate ? Visibility.Collapsed : Visibility.Visible;");
        update.Should().Contain("ToolTipService.SetToolTip(UpgradeIndicatorButton, tooltip);");
        update.Should().Contain("AutomationProperties.SetName(UpgradeIndicatorButton, accessibleName");
        update.Should().Contain("UpdateUpgradePassthroughRegions();");
        update.Should().Contain("DispatcherQueue.TryEnqueue(UpdateUpgradePassthroughRegions);");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldSyncNonClientPassthroughRegionsOnLoadResizeDpiAndVisibility()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        source.Should().Contain("private InputNonClientPointerSource? _nonClientPointerSource;");
        source.Should().Contain("InputNonClientPointerSource.GetForWindowId(AppWindow.Id)");
        source.Should().Contain("NonClientRegionKind.Passthrough");
        source.Should().Contain("ClearRegionRects(NonClientRegionKind.Passthrough)");
        source.Should().Contain("SetRegionRects(NonClientRegionKind.Passthrough, new[] { rect })");
        source.Should().Contain("TransformToVisual(null)");
        source.Should().Contain("xamlRoot.RasterizationScale");
        source.Should().Contain("bounds.X * scale");
        source.Should().Contain("bounds.Width * scale");

        var layout = ExtractMethod(source, "UpdateTitleBarLayout");
        layout.Should().Contain("TitleBar.XamlRoot");
        layout.Should().Contain("RightPaddingColumn.Width");
        layout.Should().Contain("AppWindow.TitleBar.RightInset / scale");

        var regions = ExtractMethod(source, "UpdateUpgradePassthroughRegions");
        regions.Should().Contain("UpgradeIndicatorButton.Visibility != Visibility.Visible");
        regions.Should().Contain("ClearRegionRects(NonClientRegionKind.Passthrough)");
        regions.Should().Contain("UpgradeIndicatorButton.TransformToVisual(null)");
        regions.Should().Contain("xamlRoot.RasterizationScale");
        regions.Should().Contain("new RectInt32");
        regions.Should().Contain("SetRegionRects(NonClientRegionKind.Passthrough, new[] { rect })");

        var loaded = ExtractMethod(source, "TitleBar_Loaded");
        loaded.Should().Contain("Changed += TitleBar_XamlRoot_Changed;");
        loaded.Should().Contain("UpdateTitleBarLayout();");
        loaded.Should().Contain("UpdateUpgradePassthroughRegions();");

        var sizeChanged = ExtractMethod(source, "TitleBar_SizeChanged");
        sizeChanged.Should().Contain("UpdateTitleBarLayout();");
        sizeChanged.Should().Contain("UpdateUpgradePassthroughRegions();");

        var xamlRootChanged = ExtractMethod(source, "TitleBar_XamlRoot_Changed");
        xamlRootChanged.Should().Contain("UpdateTitleBarLayout();");
        xamlRootChanged.Should().Contain("UpdateUpgradePassthroughRegions();");

        var indicatorSizeChanged = ExtractMethod(source, "UpgradeIndicatorButton_SizeChanged");
        indicatorSizeChanged.Should().Contain("UpdateUpgradePassthroughRegions();");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldActivateIndicatorToSelectedSettingsAndScrollUpdatesIntoView()
    {
        var source = AppSource.Read("MainWindow.xaml.cs");

        var click = ExtractMethod(source, "UpgradeIndicatorButton_Click");
        click.Should().Contain("OpenUpdateSettings();");

        var open = ExtractMethod(source, "OpenUpdateSettings");
        open.Should().Contain("RootNavigation.SelectedItem = RootNavigation.SettingsItem;");
        open.Should().Contain("_suppressSettingsSelectionNavigation = true;");
        open.Should().Contain("_suppressSettingsSelectionNavigation = false;");
        open.Should().Contain("if (alreadyOnSettings && RootFrame.Content is SettingsPage settingsPage)");
        open.Should().Contain("settingsPage.ScrollToUpdates();");
        open.Should().Contain("NavigateToPage(typeof(SettingsPage), SettingsPage.ScrollToUpdatesParameter);");

        var selectionChanged = ExtractMethod(source, "RootNavigation_SelectionChanged");
        selectionChanged.Should().Contain("if (_suppressSettingsSelectionNavigation)");
        selectionChanged.Should().Contain("NavigateTo(\"Settings\");");
    }

    [Fact]
    public void SettingsPage_ShouldAcceptScrollParameterAndBringUpdatesCardIntoViewAfterLoad()
    {
        var xaml = AppSource.Read("Pages/SettingsPage.xaml");
        var codeBehind = AppSource.Read("Pages/SettingsPage.xaml.cs");

        xaml.Should().Contain("<ScrollViewer x:Name=\"SettingsScrollViewer\">");
        xaml.Should().Contain("x:Name=\"UpdatesCard\"");

        codeBehind.Should().Contain("public const string ScrollToUpdatesParameter =");
        var onNavigatedTo = ExtractMethod(codeBehind, "OnNavigatedTo");
        onNavigatedTo.Should().Contain("e.Parameter as string");
        onNavigatedTo.Should().Contain("ScrollToUpdatesParameter");

        var scroll = ExtractMethod(codeBehind, "ScrollToUpdates");
        scroll.Should().Contain("UpdatesCard.StartBringIntoView();");

        var loaded = ExtractMethod(codeBehind, "SettingsPage_Loaded");
        loaded.Should().Contain("if (_scrollToUpdatesOnLoad)");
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
        service.Should().Contain("private void RaiseAnnouncement(string message)");

        var startWinContainers = ExtractMethod(service, "TryStartWinContainersUpgrade");
        startWinContainers.Should().Contain("RaiseAnnouncement(");
        var startWslc = ExtractMethod(service, "TryStartWslcUpgrade");
        startWslc.Should().Contain("RaiseAnnouncement(");
        var clear = ExtractMethod(service, "ClearUpgradeActivity");
        clear.Should().Contain("RaiseAnnouncement(");
        var progress = ExtractMethod(service, "ReportWinContainersUpgradeProgress");
        progress.Should().NotContain("RaiseAnnouncement");
        progress.Should().NotContain("AnnouncementRequested");
        progress.Should().Contain("RaiseStateChanged();");

        var handler = ExtractMethod(mainWindow, "OnUpgradeAnnouncement");
        handler.Should().Contain("UpgradeAnnouncementText.Text = message;");
        var stateChanged = ExtractMethod(mainWindow, "OnUpgradeStateChanged");
        stateChanged.Should().NotContain("UpgradeAnnouncementText");
        stateChanged.Should().NotContain("Announcement");
        mainWindow.Should().Contain("_upgradeState.AnnouncementRequested += OnUpgradeAnnouncement;");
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

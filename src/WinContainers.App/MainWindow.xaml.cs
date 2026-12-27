using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics;
using WinContainers.AI;
using WinContainers.Core;
using WinContainers.Core.Logging;
using WinContainers.Runtime;
using WinContainers_App.Pages;
using WinContainers_App.Services;
using WinContainers_App.ViewModels;
using LogLevel = WinContainers_App.Services.LogLevel;

namespace WinContainers_App;

public sealed partial class MainWindow : Window
{
    private const double DefaultAiPanelWidth = 380;
    private const double MinAiPanelWidth = 220;
    private const double MaxAiPanelWidth = 900;
    private const string IdleIndicatorAutomationName = "Update download indicator";

    private bool _isDraggingAiPanel;
    private double _dragStartPointerX;
    private double _dragStartAiPanelWidth;

    public static MainWindow? Instance { get; private set; }

    /// <summary>Shows and activates the main window, for example when a Log Window re-attaches.</summary>
    public void ShowAndActivate()
    {
        ShowWindow(_mainHwnd, SW_SHOW);
        Activate();
    }

    /// <summary>Level filter labels offered by the Output pane and Log Windows.</summary>
    public IReadOnlyList<string> LogLevelFilterLabels => LogLevelFilters.Labels;

    public Pages.DashboardPage? DashboardPageInstance { get; set; }

    private readonly INavigationService _navigation;
    private readonly IOutputService _output;
    private readonly LogWindowManager _logWindows;
    private readonly AppSettingsService _settingsService;
    private readonly UpdateStateService _updateState;
    private readonly ChatHistoryStore _chatHistory;
    private AppSettings _settings;
    private int _storageWarnFreeSpaceGb;
    private int _storageWarnStoreSizeGb;
    private nint _mainHwnd;
    private InputNonClientPointerSource? _nonClientPointerSource;
    private XamlRoot? _titleBarXamlRoot;
    private PassthroughRect? _downloadIndicatorPassthroughRect;

    public MainWindow()
    {
        InitializeComponent();
        Title = $"WinContainers v{UpdateService.CurrentVersion}";
        Instance = this;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);

        _settingsService = App.Services.GetRequiredService<AppSettingsService>();
        _updateState = App.Services.GetRequiredService<UpdateStateService>();
        TitleBar.Loaded += TitleBar_Loaded;
        TitleBar.SizeChanged += TitleBar_SizeChanged;
        DownloadIndicatorButton.SizeChanged += DownloadIndicatorButton_SizeChanged;
        _settings = _settingsService.Load();
        ShowAdministratorSessionNoticeIfNeeded();
        _storageWarnFreeSpaceGb = _settings.StorageWarnFreeSpaceGb;
        _storageWarnStoreSizeGb = _settings.StorageWarnStoreSizeGb;
        _chatHistory = App.Services.GetRequiredService<ChatHistoryStore>();
        _settingsService.SettingsSaved += OnSettingsSaved;
        _ = MeasureStorageWarningAsync();

        _navigation = ViewModelLocator.NavigationService;
        _output = ViewModelLocator.OutputService;
        _logWindows = ViewModelLocator.LogWindows;

        _settings.AiPanelWidth = NormalizeAiPanelWidth(_settings.AiPanelWidth);

        AppWindow.SetIcon("Assets/AppIcon.ico");

        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi / 96.0;
        AppWindow.Resize(new SizeInt32((int)(1320 * scale), (int)(920 * scale)));

        _navigation.SetFrame(RootFrame);

        _updateState.StateChanged += OnUpdateStateChanged;
        _updateState.AnnouncementRequested += OnUpdateAnnouncement;
        Closed += OnMainWindowClosed;
        UpdateDownloadIndicator();

        _output.OutputWritten += OnOutputWritten;
        _output.OutputCleared += OnOutputCleared;
        _logWindows.WindowsChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(UpdateOutputDetachedState);

        RootNavigation.SelectedItem = RootNavigation.MenuItems.OfType<NavigationViewItem>().First();
        NavigateTo("Dashboard");
        ApplyAiAssistantGate();

        _mainHwnd = hwnd;

        AppWindow.Closing += (_, args) =>
        {
            if (_logWindows.DecideMainWindowClose() == MainWindowCloseAction.Hide)
            {
                args.Cancel = true;
                AppWindow.Hide();
                return;
            }

            TrayService.Stop();
        };

        _logWindows.LastWindowClosed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (AppWindow.IsVisible)
            {
                return;
            }

            TrayService.Stop();
            Application.Current.Exit();
        });

        TrayService.ShowWindowRequested += () => DispatcherQueue.TryEnqueue(() =>
        {
            ShowWindow(_mainHwnd, SW_SHOW);
            Activate();
        });

        TrayService.ExitRequested += () => DispatcherQueue.TryEnqueue(() =>
        {
            TrayService.Stop();
            Application.Current.Exit();
        });

        TrayService.Start();
    }

    private void OnUpdateStateChanged(object? sender, EventArgs e)
    {
        UpdateDownloadIndicator();
    }

    private void OnUpdateAnnouncement(object? sender, string message)
    {
        // Clear first so repeating the same outcome text still re-triggers the live region.
        UpdateAnnouncementText.Text = string.Empty;
        UpdateAnnouncementText.Text = message;
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        _updateState.StateChanged -= OnUpdateStateChanged;
        _updateState.AnnouncementRequested -= OnUpdateAnnouncement;
        _settingsService.SettingsSaved -= OnSettingsSaved;
        _output.OutputWritten -= OnOutputWritten;
        _output.OutputCleared -= OnOutputCleared;

        if (_titleBarXamlRoot is not null)
        {
            _titleBarXamlRoot.Changed -= TitleBar_XamlRoot_Changed;
            _titleBarXamlRoot = null;
        }
    }

    private void UpdateDownloadIndicator()
    {
        var state = _updateState.Current;
        var isActive = state.IsUpdateActive;
        var wasVisible = DownloadIndicatorButton.Visibility == Visibility.Visible;
        DownloadIndicatorButton.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
        var visibilityChanged = wasVisible != isActive;

        if (isActive)
        {
            var isIndeterminate = state.IsUpdateIndeterminate;
            var percent = state.ActivePercent ?? 0;

            DownloadIndicatorProgressRing.IsActive = true;
            DownloadIndicatorProgressRing.IsIndeterminate = isIndeterminate;
            DownloadIndicatorProgressRing.Value = percent;
            DownloadIndicatorPercentText.Text = isIndeterminate ? string.Empty : $"{percent}%";
            DownloadIndicatorPercentText.Visibility = isIndeterminate ? Visibility.Collapsed : Visibility.Visible;
            ToolTipService.SetToolTip(DownloadIndicatorButton, state.ActiveTooltip);
            AutomationProperties.SetName(DownloadIndicatorButton, state.ActiveAccessibleName);
        }
        else
        {
            DownloadIndicatorProgressRing.IsActive = false;
            DownloadIndicatorProgressRing.IsIndeterminate = false;
            DownloadIndicatorProgressRing.Value = 0;
            DownloadIndicatorPercentText.Text = string.Empty;
            DownloadIndicatorPercentText.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(DownloadIndicatorButton, null);
            AutomationProperties.SetName(DownloadIndicatorButton, IdleIndicatorAutomationName);
        }

        if (visibilityChanged)
        {
            UpdateDownloadIndicatorPassthrough();
            DispatcherQueue.TryEnqueue(UpdateDownloadIndicatorPassthrough);
        }
    }

    private void TitleBar_Loaded(object sender, RoutedEventArgs e)
    {
        if (TitleBar.XamlRoot is { } xamlRoot && !ReferenceEquals(_titleBarXamlRoot, xamlRoot))
        {
            if (_titleBarXamlRoot is not null)
            {
                _titleBarXamlRoot.Changed -= TitleBar_XamlRoot_Changed;
            }

            _titleBarXamlRoot = xamlRoot;
            _titleBarXamlRoot.Changed += TitleBar_XamlRoot_Changed;
        }

        UpdateTitleBarLayout();
        UpdateDownloadIndicatorPassthrough();
    }

    private void TitleBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateTitleBarLayout();
        UpdateDownloadIndicatorPassthrough();
    }

    private void TitleBar_XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        UpdateTitleBarLayout();
        UpdateDownloadIndicatorPassthrough();
    }

    private void DownloadIndicatorButton_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateDownloadIndicatorPassthrough();
    }

    private void UpdateTitleBarLayout()
    {
        if (TitleBar.XamlRoot is not { } xamlRoot)
        {
            return;
        }

        if (DownloadIndicatorLayout.ComputeRightPaddingDip(
                AppWindow.TitleBar.RightInset,
                xamlRoot.RasterizationScale) is { } rightPadding)
        {
            RightPaddingColumn.Width = new GridLength(rightPadding);
        }
    }

    private void UpdateDownloadIndicatorPassthrough()
    {
        if (!TitleBar.IsLoaded)
        {
            return;
        }

        _nonClientPointerSource ??= InputNonClientPointerSource.GetForWindowId(AppWindow.Id);

        var existing = _nonClientPointerSource.GetRegionRects(NonClientRegionKind.Passthrough);
        var existingRects = existing is null
            ? Array.Empty<PassthroughRect>()
            : existing.Select(rect => new PassthroughRect(rect.X, rect.Y, rect.Width, rect.Height)).ToArray();
        var update = DownloadIndicatorLayout.ReconcilePassthroughRegions(
            existingRects,
            _downloadIndicatorPassthroughRect,
            ComputeDownloadIndicatorPassthroughRect());
        _downloadIndicatorPassthroughRect = update.OwnedRect;

        if (!update.Changed)
        {
            return;
        }

        if (update.Regions.Count == 0)
        {
            _nonClientPointerSource.ClearRegionRects(NonClientRegionKind.Passthrough);
            return;
        }

        _nonClientPointerSource.SetRegionRects(
            NonClientRegionKind.Passthrough,
            update.Regions
                .Select(rect => new RectInt32
                {
                    X = rect.X,
                    Y = rect.Y,
                    Width = rect.Width,
                    Height = rect.Height,
                })
                .ToArray());
    }

    private PassthroughRect? ComputeDownloadIndicatorPassthroughRect()
    {
        if (DownloadIndicatorButton.Visibility != Visibility.Visible
            || DownloadIndicatorButton.XamlRoot is not { } xamlRoot
            || DownloadIndicatorButton.ActualWidth <= 0
            || DownloadIndicatorButton.ActualHeight <= 0)
        {
            return null;
        }

        var bounds = DownloadIndicatorButton.TransformToVisual(null).TransformBounds(
            new Rect(0, 0, DownloadIndicatorButton.ActualWidth, DownloadIndicatorButton.ActualHeight));
        return DownloadIndicatorLayout.ComputePassthroughRect(
            isVisible: true,
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height,
            xamlRoot.RasterizationScale);
    }

    private void DownloadIndicatorButton_Click(object sender, RoutedEventArgs e)
    {
        OpenUpdateSettings();
    }

    private void OpenUpdateSettings()
    {
        if (RootFrame.Content is SettingsPage settingsPage)
        {
            RootNavigation.Visibility = Visibility.Visible;
            RootNavigation.SelectedItem = RootNavigation.SettingsItem;
            settingsPage.ScrollToUpdates();
            return;
        }

        NavigateTo("Settings", SettingsPage.ScrollToUpdatesParameter);
        RootNavigation.SelectedItem = RootNavigation.SettingsItem;
    }

    private void ShowAdministratorSessionNoticeIfNeeded()
    {
        if (_settings.AdministratorSessionNoticeShown)
        {
            return;
        }

        if (!Directory.Exists(GetAdministratorSessionDirectory()))
        {
            return;
        }

        _settings.AdministratorSessionNoticeShown = true;
        _settingsService.Save(_settings);
        AdminSessionNoticeBar.Visibility = Visibility.Visible;
        AdminSessionNoticeBar.IsOpen = true;
    }

    private static string GetAdministratorSessionDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "wslc", "sessions", $"wslc-cli-admin-{Environment.UserName}");
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    private const int SW_SHOW = 5;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private LogLevel _minLogLevel = LogLevel.Info;

    private void OnOutputWritten(object? sender, OutputWrittenEventArgs e)
    {
        if (e.Level < _minLogLevel) return;

        DispatcherQueue.TryEnqueue(() =>
        {
            var prefix = OutputTextBlock.Text.Length > 0 ? "\n" : "";
            OutputTextBlock.Text += $"{prefix}{e.Message}";
            OutputTabText.Text = $"Last output: {DateTime.Now:HH:mm:ss}";
            OutputScrollViewer.ChangeView(null, OutputScrollViewer.ScrollableHeight, null);
        });
    }

    private void OnOutputCleared(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            OutputTextBlock.Text = string.Empty;
            OutputTabText.Text = "Cleared";
        });
    }

    private void OnSettingsSaved(object? sender, SettingsSavedEventArgs e)
    {
        // Saves can originate from background work (for example the startup update
        // check), so always apply the reloaded snapshot on the window's thread.
        var dispatcherQueue = DispatcherQueue;
        if (dispatcherQueue is null)
        {
            return;
        }

        if (dispatcherQueue.HasThreadAccess)
        {
            // UI-thread saves must apply immediately; the queued path can be
            // deferred while a modal dialog's message loop is unwinding.
            ApplySavedSettings();
            return;
        }

        dispatcherQueue.TryEnqueue(ApplySavedSettings);
    }

    private void ApplySavedSettings()
    {
        _settings = _settingsService.Load();
        _settings.AiPanelWidth = NormalizeAiPanelWidth(_settings.AiPanelWidth);
        ApplyAiAssistantGate();

        if (_settings.StorageWarnFreeSpaceGb != _storageWarnFreeSpaceGb
            || _settings.StorageWarnStoreSizeGb != _storageWarnStoreSizeGb)
        {
            _storageWarnFreeSpaceGb = _settings.StorageWarnFreeSpaceGb;
            _storageWarnStoreSizeGb = _settings.StorageWarnStoreSizeGb;
            _ = MeasureStorageWarningAsync();
        }
    }

    private async Task MeasureStorageWarningAsync()
    {
        // Before the prerequisites are known to be OK there is nothing meaningful to
        // warn about: on a fresh install the WSLC store does not exist yet and the
        // warning would cover the onboarding screen. Wait for both WSLC to be
        // available and onboarding to be completed (Continue re-runs this check).
        if (!RuntimeTools.IsExecutableAvailable("wslc") || OnboardingViewModel.IsFirstRun())
        {
            StorageWarningBar.IsOpen = false;
            StorageWarningBar.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            var storage = App.Services.GetRequiredService<StorageUsageService>();
            var settings = _settingsService.Load();
            var report = await storage.MeasureAsync(
                settings.StorageWarnFreeSpaceGb,
                settings.StorageWarnStoreSizeGb,
                CancellationToken.None);

            DispatcherQueue.TryEnqueue(() =>
            {
                StorageWarningBar.Title = report.WarningTitle;
                StorageWarningBar.Message = report.WarningMessage;
                StorageWarningBar.IsOpen = report.HasWarning;
                StorageWarningBar.Visibility = report.HasWarning ? Visibility.Visible : Visibility.Collapsed;
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MainWindow] Storage measurement failed: {ex}");
        }
    }

    private void StorageWarningBar_ActionButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateToPage(typeof(SettingsPage));
    }

    /// <summary>
    /// The one decision path for every In-App Assistant surface in the shell. It hides
    /// or shows the sidebar entry point, restores the panel only when the policy allows
    /// it, and clears stale state while the assistant is off.
    /// </summary>
    private void ApplyAiAssistantGate()
    {
        var decision = ResolveAiAssistantDecision();

        ToggleAiPanelButton.Visibility = decision.EntryPointAvailable
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!decision.Enabled)
        {
            if (_settings.ShowAiPanel)
            {
                // Clear the saved open state in the same pass so a stale panel cannot
                // spring back the next time the assistant is enabled.
                _settings.ShowAiPanel = false;
                _settingsService.Save(_settings);
            }

            ApplyAiPanelState(false, persist: false);

            // Release the loaded panel page as well. A fresh AiPage on the next
            // enable open runs its Loaded setup check and unsubscribes on Unload.
            AiPanelFrame.Content = null;

            if (RootFrame.Content is AiPage)
            {
                RootNavigation.SelectedItem = RootNavigation.MenuItems.OfType<NavigationViewItem>().First();
                NavigateTo("Dashboard");
            }

            // GoBack/GoForward bypass the route guards, so an earlier AI entry
            // left in either stack could reopen the assistant after opt-out.
            RemoveAiPagesFromNavigationHistory();
            SyncAiSettingsPage();
            return;
        }

        ApplyAiPanelState(decision.ShouldRestorePanel, persist: false);
        SyncAiSettingsPage();
    }

    private void SyncAiSettingsPage()
    {
        if (RootFrame.Content is SettingsPage settingsPage)
        {
            settingsPage.RefreshAiState();
        }
    }

    private void RemoveAiPagesFromNavigationHistory()
    {
        RemoveAiPages(RootFrame.BackStack);
        RemoveAiPages(RootFrame.ForwardStack);

        static void RemoveAiPages(IList<PageStackEntry> stack)
        {
            for (var i = stack.Count - 1; i >= 0; i--)
            {
                if (stack[i].SourcePageType == typeof(AiPage))
                {
                    stack.RemoveAt(i);
                }
            }
        }
    }

    private AiAssistantDecision ResolveAiAssistantDecision()
    {
        var evidence = AiChatService.ToEvidence(_settings, _chatHistory);
        return AiAssistantPolicy.Decide(_settings.AiEnabled, evidence);
    }

    private void LogLevelFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _minLogLevel = LogLevelFilters.MinimumLevel(LogLevelFilter.SelectedItem as string);
    }

    private void RootNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            if (RootFrame.Content is SettingsPage)
            {
                return;
            }

            NavigateTo("Settings");
            return;
        }

        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
        {
            NavigateTo(tag);
        }
    }

    private void ToggleAiPanelButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ResolveAiAssistantDecision().EntryPointAvailable)
        {
            return;
        }

        SetAiPanelOpen(!_settings.ShowAiPanel);
    }

    // The Terminal item lives in the NavigationView pane footer as raw content, so it is
    // outside the NavigationView selection model. Wire its Tapped handler directly so it
    // still navigates to TerminalPage. Clear the root selection so that returning to the
    // Dashboard menu item re-fires SelectionChanged and restores the Dashboard (otherwise
    // the frame would stay on TerminalPage and the dashboard side nav would not reappear).
    private void TerminalNavItem_Tapped(object sender, TappedRoutedEventArgs e)
    {
        RootNavigation.SelectedItem = null;
        NavigateTo("Terminal");
    }

    private void SetAiPanelOpen(bool isOpen)
    {
        ApplyAiPanelState(isOpen, persist: true);
    }

    private void ApplyAiPanelState(bool isOpen, bool persist)
    {
        _settings.ShowAiPanel = isOpen;

        var width = NormalizeAiPanelWidth(_settings.AiPanelWidth);
        _settings.AiPanelWidth = width;

        if (persist)
        {
            _settingsService.Save(_settings);
        }

        AiPanelColumn.Width = isOpen ? new GridLength(width) : new GridLength(0);
        AiPanelSplitterColumn.Width = isOpen ? new GridLength(16) : new GridLength(0);
        AiPanelResizeGrip.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        AiPanelHost.Width = isOpen ? width : 0;
        AiPanelHost.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        AiPanelToggleText.Text = isOpen ? "Hide AI" : "AI";
        ToolTipService.SetToolTip(ToggleAiPanelButton, isOpen ? "Hide AI assistant panel" : "Show AI assistant panel");

        if (isOpen)
        {
            EnsureAiPanelLoaded();
        }
    }

    private static double NormalizeAiPanelWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0)
        {
            return DefaultAiPanelWidth;
        }

        return Math.Clamp(width, MinAiPanelWidth, MaxAiPanelWidth);
    }

    private void EnsureAiPanelLoaded()
    {
        if (AiPanelFrame.Content is null)
        {
            AiPanelFrame.Navigate(typeof(AiPage));
        }
    }

    private void AiPanelResizeGrip_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingAiPanel = true;
        _dragStartPointerX = e.GetCurrentPoint(null).Position.X;
        _dragStartAiPanelWidth = AiPanelColumn.ActualWidth;
        AiPanelResizeGrip.CapturePointer(e.Pointer);
    }

    private void AiPanelResizeGrip_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingAiPanel)
        {
            return;
        }

        var pointerX = e.GetCurrentPoint(null).Position.X;
        var deltaX = pointerX - _dragStartPointerX;
        var desiredWidth = Math.Clamp(_dragStartAiPanelWidth - deltaX, MinAiPanelWidth, MaxAiPanelWidth);

        _settings.AiPanelWidth = desiredWidth;
        AiPanelColumn.Width = new GridLength(desiredWidth);
        AiPanelHost.Width = desiredWidth;
    }

    private void AiPanelResizeGrip_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingAiPanel = false;
        _settings.AiPanelWidth = NormalizeAiPanelWidth(_settings.AiPanelWidth);
        _settingsService.Save(_settings);
        AiPanelResizeGrip.ReleasePointerCapture(e.Pointer);
    }

    private void NavigateTo(string tag, object? parameter = null)
    {
        if (tag == "AI" && !ResolveAiAssistantDecision().EntryPointAvailable)
        {
            // The In-App Assistant has no internal route while it is disabled.
            tag = "Dashboard";
        }

        if (tag == "Settings")
        {
            NavigateToSettings(parameter);
            return;
        }

        Type pageType = tag switch
        {
            "Dashboard" or "Overview" or "Containers" or "Images" or "CreateContainer" or "TemplateCatalog" or "Stacks" or "Volumes" or "Networks" => typeof(DashboardPage),
            "AI" => typeof(AiPage),
            "Terminal" => typeof(TerminalPage),
            _ => typeof(DashboardPage)
        };

        // Show/hide navigation based on page type
        RootNavigation.Visibility = pageType == typeof(OnboardingPage)
            ? Visibility.Collapsed
            : Visibility.Visible;

        NavigateFrame(tag, () =>
        {
            if (pageType == typeof(DashboardPage))
            {
                var dashboardSection = NormalizeDashboardSection(tag);
                if (RootFrame.Content is DashboardPage currentDashboard)
                {
                    currentDashboard.ShowSection(dashboardSection);
                    return;
                }

                RootFrame.Navigate(pageType);
                if (RootFrame.Content is DashboardPage dashboard)
                {
                    dashboard.ShowSection(dashboardSection);
                }

                return;
            }

            RootFrame.Navigate(pageType);
        });
    }

    private void NavigateToSettings(object? parameter = null)
    {
        RootNavigation.Visibility = Visibility.Visible;
        NavigateFrame("Settings", () => RootFrame.Navigate(typeof(SettingsPage), parameter));
    }

    private void NavigateFrame(string tag, Action navigate)
    {
        try
        {
            navigate();
        }
        catch (Exception ex)
        {
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "WinContainers-nav-error.log"),
                $"{DateTime.Now:O} NavigateTo({tag}): {ex}\n{ex.StackTrace}");
            throw;
        }
    }

    private static string NormalizeDashboardSection(string tag)
        => tag switch
        {
            "Dashboard" or "Overview" => "Overview",
            "Containers" or "Images" or "CreateContainer" or "TemplateCatalog" or "Stacks" or "Volumes" or "Networks" => tag,
            _ => "Overview"
        };

    public void NavigateToPage(Type pageType, object? parameter = null)
    {
        if (pageType == typeof(AiPage) && !ResolveAiAssistantDecision().EntryPointAvailable)
        {
            NavigateTo("Dashboard");
            return;
        }

        RootFrame.Navigate(pageType, parameter);
    }

    public void NavigateToMainContent()
    {
        RootNavigation.Visibility = Visibility.Visible;
        NavigateTo("Dashboard");
        _ = MeasureStorageWarningAsync();
    }

    public void NavigateBack()
    {
        if (RootFrame.CanGoBack)
            RootFrame.GoBack();
    }

    private enum OutputPaneState { Collapsed, Expanded }
    private OutputPaneState _outputPaneState = OutputPaneState.Collapsed;

    private bool _isDraggingSplitter;
    private double _dragStartY;
    private double _totalHeight;
    private double _lastContentHeight;

    private void ToggleBottomPaneButton_Click(object sender, RoutedEventArgs e)
    {
        _outputPaneState = _outputPaneState == OutputPaneState.Collapsed
            ? OutputPaneState.Expanded
            : OutputPaneState.Collapsed;

        switch (_outputPaneState)
        {
            case OutputPaneState.Collapsed:
                ContentRow.Height = new GridLength(1, GridUnitType.Star);
                BottomContentRow.Height = new GridLength(0);
                OutputScrollViewer.Visibility = Visibility.Collapsed;
                ToggleBottomPaneButton.Content = "Show output";
                ToolTipService.SetToolTip(ToggleBottomPaneButton, "Show output pane");
                break;
            case OutputPaneState.Expanded:
                ContentRow.Height = new GridLength(1, GridUnitType.Star);
                BottomContentRow.Height = new GridLength(240);
                OutputScrollViewer.Visibility = Visibility.Visible;
                ToggleBottomPaneButton.Content = "Hide output";
                ToolTipService.SetToolTip(ToggleBottomPaneButton, "Hide output pane");
                break;
        }
    }

    private void OutputSplitter_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingSplitter = true;
        _dragStartY = e.GetCurrentPoint(null).Position.Y;
        _totalHeight = AppWindow.Size.Height - 8;
        _lastContentHeight = ContentRow.ActualHeight;
        OutputSplitter.CapturePointer(e.Pointer);
    }

    private void OutputSplitter_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSplitter) return;

        var delta = e.GetCurrentPoint(null).Position.Y - _dragStartY;
        var desiredContent = _lastContentHeight + delta;
        var contentPixels = Math.Max(240, Math.Min(_totalHeight - 180, desiredContent));
        var bottomPixels = Math.Max(140, Math.Min(_totalHeight - 240, _totalHeight - contentPixels));

        ContentRow.Height = new GridLength(contentPixels);
        BottomContentRow.Height = new GridLength(bottomPixels);
        _outputPaneState = OutputPaneState.Expanded;
        ToggleBottomPaneButton.Content = "\uE011";
        ToolTipService.SetToolTip(ToggleBottomPaneButton, "Expand output pane");
    }

    private void OutputSplitter_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingSplitter = false;
        OutputSplitter.ReleasePointerCapture(e.Pointer);
    }

    private void ClearOutputButton_Click(object sender, RoutedEventArgs e)
    {
        OutputTextBlock.Text = string.Empty;
        OutputTabText.Text = "Cleared";
        _output.Clear();
    }

    private void PopOutOutputButton_Click(object sender, RoutedEventArgs e) =>
        _logWindows.Open(LogSource.Output);

    private void ReattachOutputButton_Click(object sender, RoutedEventArgs e) =>
        _logWindows.Close(LogSource.Output);

    private void UpdateOutputDetachedState()
    {
        var detached = _logWindows.IsOpen(LogSource.Output);
        OutputDetachedText.Visibility = detached ? Visibility.Visible : Visibility.Collapsed;
        ReattachOutputButton.Visibility = detached ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.RightEdgeAlignedTop
        };

        var stack = new StackPanel
        {
            Spacing = 8,
            Padding = new Thickness(8)
        };

        stack.Children.Add(new TextBlock
        {
            Text = "Help & Diagnostics",
            Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style ?? new Style()
        });

        var versionBtn = new Button { Content = "Check WSLC version" };
        versionBtn.Click += async (_, _) =>
        {
            EnsureOutputPaneVisible();
            _output.Write("Checking WSLC version...");
            var version = await App.Services.GetRequiredService<IWslcServiceClient>().GetVersionAsync();
            _output.Write($"WSLC: {WslcVersionFormatter.Format(version)}");
        };
        stack.Children.Add(versionBtn);

        var wslStatusBtn = new Button { Content = "Check WSL status" };
        wslStatusBtn.Click += async (_, _) =>
        {
            EnsureOutputPaneVisible();
            _output.Write("Checking WSL status...");
            var status = await GetWslStatusAsync();
            foreach (var line in status)
            {
                _output.Write($"  {line}");
            }
        };
        stack.Children.Add(wslStatusBtn);

        flyout.Content = stack;
        flyout.ShowAt(HelpButton);
    }

    private static async Task<List<string>> GetWslStatusAsync()
    {
        var statusResult = await RunCommandAsync("wsl.exe", new[] { "--status" }, timeoutSeconds: 15);
        var versionResult = await RunCommandAsync("wsl.exe", new[] { "--version" }, timeoutSeconds: 15);

        var allLines = new List<string>();

        if (statusResult.ExitCode == 0)
        {
            var output = NormalizeCommandOutput(statusResult.Output);
            var statusLines = ExtractInterestingLines(output, new[]
            {
                "Default Distribution",
                "Default Version"
            });
            allLines.AddRange(statusLines);
        }

        if (versionResult.ExitCode == 0)
        {
            var output = NormalizeCommandOutput(versionResult.Output);
            var versionLines = ExtractInterestingLines(output, new[]
            {
                "WSL version",
                "WSLg version",
                "MSRDC version",
                "Direct3D version",
                "DXCore version",
                "Windows version",
                "Kernel version"
            });
            allLines.AddRange(versionLines);
        }

        if (allLines.Count > 0)
        {
            return allLines;
        }

        var error = string.IsNullOrWhiteSpace(statusResult.Output)
            ? "WSL is not installed or `wsl --status` failed."
            : statusResult.Output;
        return new List<string> { error };
    }

    private static List<string> ExtractInterestingLines(string output, string[] keywords)
    {
        return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => keywords.Any(keyword => line.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private static async Task<(int ExitCode, string Output)> RunCommandAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutSeconds)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process
        {
            StartInfo = startInfo
        };

        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException ex)
            {
                Debug.WriteLine($"[MainWindow] Timed-out process already exited: {ex.Message}");
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Debug.WriteLine($"[MainWindow] Failed to kill timed-out process: {ex.Message}");
            }

            return (-1, $"Command timed out after {timeoutSeconds} seconds.");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        var combined = string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n{stderr}";
        return (process.ExitCode, combined.Trim());
    }

    private static string NormalizeCommandOutput(string output) =>
        output.Replace("\0", string.Empty, StringComparison.Ordinal).Trim();

    public void EnsureOutputPaneVisible()
    {
        if (_outputPaneState == OutputPaneState.Expanded)
        {
            return;
        }

        _outputPaneState = OutputPaneState.Expanded;
        ContentRow.Height = new GridLength(1, GridUnitType.Star);
        BottomContentRow.Height = new GridLength(240);
        OutputScrollViewer.Visibility = Visibility.Visible;
        ToggleBottomPaneButton.Content = "Hide output";
        ToolTipService.SetToolTip(ToggleBottomPaneButton, "Hide output pane");
    }

}

using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using WinContainers.Core.Logging;
using WinContainers_App.Services;
using WinContainers_App.ViewModels;

namespace WinContainers_App;

/// <summary>
/// A top-level window that mirrors one shared Log Session. It owns only its per-view view model,
/// so it shows exactly what the in-app Logs tab shows, and closing it detaches that view without
/// discarding the session buffer. Geometry, wrap, always-on-top and the level filter are
/// remembered per Log Source through <see cref="AppSettingsService"/>.
/// </summary>
public sealed partial class LogWindow : Window
{
    private static readonly object SettingsWriteGate = new();

    private readonly LogWindowManager _manager;
    private readonly LogSessionRegistry _registry;
    private readonly AppSettingsService _settingsService;
    private readonly LogSourceDisplayNames _sourceNames;
    private readonly DispatcherQueueTimer _geometrySaveTimer;
    private readonly ObservableCollection<LogSourceChoice> _sourceChoices = [];

    private bool _initialized;
    private bool _suppressScroll;
    private bool _suppressSelection;

    public LogWindow(
        LogSource source,
        LogSessionRegistry registry,
        LogWindowManager manager,
        AppSettingsService settingsService,
        IOutputService output,
        LogSourceDisplayNames sourceNames)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(sourceNames);

        Source = source;
        _manager = manager;
        _registry = registry;
        _settingsService = settingsService;
        _sourceNames = sourceNames;
        ViewModel = new LogSessionViewModel(registry, manager.Tracker, output);

        InitializeComponent();

        Title = $"Logs - {_sourceNames.For(source)}";
        AppWindow.SetIcon("Assets/AppIcon.ico");
        SourcePicker.ItemsSource = _sourceChoices;

        _geometrySaveTimer = DispatcherQueue.CreateTimer();
        _geometrySaveTimer.Interval = TimeSpan.FromMilliseconds(600);
        _geometrySaveTimer.IsRepeating = false;
        _geometrySaveTimer.Tick += (_, _) => SaveGeometry();

        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.ScrollToEndRequested += OnScrollToEndRequested;

        RestorePreferences();
        ViewModel.Attach(source);
        PopulateSourcePicker();
        ApplySourceUi();

        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnClosed;

        _initialized = true;
    }

    /// <summary>The Log Source this window mirrors.</summary>
    public LogSource Source { get; private set; }

    /// <summary>Per-view projection of the shared Log Session.</summary>
    public LogSessionViewModel ViewModel { get; }

    private void RestorePreferences()
    {
        var preferences = new LogViewPreferencesStore(
            _settingsService.Load().LogViewPreferencesBySource).Get(Source);

        if (preferences.Geometry is { } geometry)
        {
            // DisplayArea.FindAll() is a WinRT-projected list; enumerating it through LINQ throws
            // InvalidCastException in the CsWinRT projection, so walk it by index instead.
            var areas = DisplayArea.FindAll();
            var displays = new ScreenRect[areas.Count];
            for (var index = 0; index < areas.Count; index++)
            {
                var area = areas[index];
                displays[index] = new ScreenRect(
                    area.OuterBounds.X, area.OuterBounds.Y, area.OuterBounds.Width, area.OuterBounds.Height);
            }
            var placed = LogWindowPlacement.EnsureVisible(geometry, displays);
            AppWindow.MoveAndResize(new RectInt32(placed.X, placed.Y, placed.Width, placed.Height));
            if (placed.IsMaximized && AppWindow.Presenter is OverlappedPresenter maximum)
            {
                maximum.Maximize();
            }
        }
        else
        {
            AppWindow.Resize(new SizeInt32(LogWindowGeometry.DefaultWidth, LogWindowGeometry.DefaultHeight));
        }

        ViewModel.SetWrap(preferences.WordWrap);
        WrapToggle.IsChecked = preferences.WordWrap;
        ApplyWrap();

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = preferences.AlwaysOnTop;
        }

        ViewModel.IsAlwaysOnTop = preferences.AlwaysOnTop;
        AlwaysOnTopToggle.IsChecked = preferences.AlwaysOnTop;

        _suppressSelection = true;
        LevelFilter.SelectedItem = preferences.LevelFilter;
        _suppressSelection = false;
        ViewModel.LevelFilter = preferences.LevelFilter;
    }

    private void PopulateSourcePicker()
    {
        var choices = LogSourceChoices.BuildChoices(
            Source,
            _registry.Sessions.Select(session => session.Source),
            _sourceNames.For);

        _suppressSelection = true;
        if (!ChoicesMatch(_sourceChoices, choices))
        {
            _sourceChoices.Clear();
            foreach (var choice in choices)
            {
                _sourceChoices.Add(choice);
            }
        }

        SourcePicker.SelectedItem = _sourceChoices.FirstOrDefault(choice => choice.Source == Source);
        _suppressSelection = false;
    }

    private static bool ChoicesMatch(
        IReadOnlyList<LogSourceChoice> current,
        IReadOnlyList<LogSourceChoice> next)
    {
        if (current.Count != next.Count)
        {
            return false;
        }

        for (var index = 0; index < current.Count; index++)
        {
            if (current[index] != next[index])
            {
                return false;
            }
        }

        return true;
    }

    private void SourcePicker_DropDownOpened(object? sender, object e) => PopulateSourcePicker();

    private void ApplySourceUi()
    {
        LevelFilter.Visibility = Source.Kind == LogSourceKind.Output
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateActionState();
    }

    private void UpdateActionState()
    {
        var removed = ViewModel.IsRemoved;
        RemovedBanner.Visibility = removed ? Visibility.Visible : Visibility.Collapsed;
        PauseResumeButton.IsEnabled = !removed;
        ReattachButton.IsEnabled = !removed;
        RetryButton.IsEnabled = !removed;
        RetryButton.Visibility = ViewModel.CanRetry && !removed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyWrap()
    {
        var wrap = ViewModel.IsWrapped;
        LogText.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        LogScrollViewer.HorizontalScrollBarVisibility =
            wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        LogScrollViewer.HorizontalScrollMode = wrap ? ScrollMode.Disabled : ScrollMode.Enabled;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LogSessionViewModel.IsRemoved)
            or nameof(LogSessionViewModel.CanRetry))
        {
            DispatcherQueue.TryEnqueue(UpdateActionState);
        }
    }

    private void OnScrollToEndRequested(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            _suppressScroll = true;
            if (!LogScrollViewer.ChangeView(null, LogScrollViewer.ScrollableHeight, null))
            {
                _suppressScroll = false;
            }
        });

    private void LogScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_suppressScroll)
        {
            if (!e.IsIntermediate)
            {
                _suppressScroll = false;
            }

            return;
        }

        var atBottom = LogTailState.IsAtBottom(
            LogScrollViewer.VerticalOffset, LogScrollViewer.ScrollableHeight);
        ViewModel.NotifyScrolled(atBottom);
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_initialized || (!args.DidPositionChange && !args.DidSizeChange))
        {
            return;
        }

        _geometrySaveTimer.Stop();
        _geometrySaveTimer.Start();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args) => SaveGeometry();

    private void SaveGeometry()
    {
        if (!_initialized)
        {
            return;
        }

        var position = AppWindow.Position;
        var size = AppWindow.Size;
        var isMaximized = AppWindow.Presenter is OverlappedPresenter
        {
            State: OverlappedPresenterState.Maximized,
        };

        SavePreferences(store =>
        {
            var previous = store.GetGeometry(Source);
            LogWindowGeometry geometry;

            if (isMaximized && previous is not null)
            {
                // The reported bounds are the maximized ones; keep the remembered restore bounds.
                geometry = new LogWindowGeometry
                {
                    X = previous.X,
                    Y = previous.Y,
                    Width = previous.Width,
                    Height = previous.Height,
                    IsMaximized = true,
                };
            }
            else
            {
                geometry = new LogWindowGeometry
                {
                    X = position.X,
                    Y = position.Y,
                    Width = size.Width,
                    Height = size.Height,
                    IsMaximized = isMaximized,
                };
            }

            store.SaveGeometry(Source, geometry);
        });
    }

    private void SavePreferences(Action<LogViewPreferencesStore> update) => UpdatePreferences(update);

    private void UpdatePreferences(Action<LogViewPreferencesStore> update)
    {
        // Two Log Windows share one settings file; serialize the load-mutate-save sequence so
        // they cannot clobber each other's changes.
        lock (SettingsWriteGate)
        {
            var settings = _settingsService.Load();
            var store = new LogViewPreferencesStore(settings.LogViewPreferencesBySource);
            update(store);
            _settingsService.Save(settings);
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _geometrySaveTimer.Stop();
        ViewModel.ScrollToEndRequested -= OnScrollToEndRequested;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.Detach();
        _manager.HandleClosed(Source);
    }

    private void SourcePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection
            || SourcePicker.SelectedItem is not LogSourceChoice choice
            || choice.Source == Source)
        {
            return;
        }

        // Retarget this window in place. If the destination already has a window (or cannot be
        // registered) the current window is kept and the picker reverts to its source.
        if (!_manager.Retarget(this, Source, choice.Source))
        {
            RevertSourcePicker();
            return;
        }

        SwitchSource(choice.Source);
    }

    private void RevertSourcePicker()
    {
        _suppressSelection = true;
        SourcePicker.SelectedItem = _sourceChoices.FirstOrDefault(choice => choice.Source == Source);
        _suppressSelection = false;
    }

    private void SwitchSource(LogSource chosen)
    {
        // Persist the state of the source being left before retitling.
        _geometrySaveTimer.Stop();
        SaveGeometry();
        ViewModel.Detach();

        Source = chosen;
        Title = $"Logs - {_sourceNames.For(chosen)}";

        RestorePreferences();
        ViewModel.Attach(chosen);
        PopulateSourcePicker();
        ApplySourceUi();
    }

    private void PauseResumeButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.TogglePause();
        PauseResumeButton.Content = ViewModel.IsPaused ? "Resume" : "Pause";
    }

    private void WrapToggle_Click(object sender, RoutedEventArgs e)
    {
        var wrap = ViewModel.ToggleWrap();
        WrapToggle.IsChecked = wrap;
        ApplyWrap();
        SavePreferences(store => store.SaveWordWrap(Source, wrap));
    }

    private void AlwaysOnTopToggle_Click(object sender, RoutedEventArgs e)
    {
        var on = AlwaysOnTopToggle.IsChecked == true;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = on;
        }

        ViewModel.IsAlwaysOnTop = on;
        SavePreferences(store => store.SaveAlwaysOnTop(Source, on));
    }

    private void LevelFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || LevelFilter.SelectedItem is not string filter)
        {
            return;
        }

        ViewModel.LevelFilter = filter;
        SavePreferences(store => store.SaveLevelFilter(Source, filter));
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(ViewModel.CopyText);
        Clipboard.SetContent(package);
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e) => ViewModel.Clear();

    private void RetryButton_Click(object sender, RoutedEventArgs e) => ViewModel.Retry();

    private void ReattachButton_Click(object sender, RoutedEventArgs e)
    {
        MainWindow.Instance?.ShowAndActivate();
        Close();
    }
}

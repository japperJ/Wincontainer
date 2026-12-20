using Microsoft.UI.Xaml;
using WinContainers.Core.Logging;
using WinContainers_App.Services;
using WinContainers_App.ViewModels;

namespace WinContainers_App;

/// <summary>
/// A top-level window that mirrors one shared Log Session. It owns only its per-view view model,
/// so it shows exactly what the in-app Logs tab shows, and closing it detaches that view without
/// discarding the session buffer.
/// </summary>
public sealed partial class LogWindow : Window
{
    private readonly LogWindowManager _manager;

    public LogWindow(LogSource source, LogSessionRegistry registry, LogWindowManager manager)
    {
        ViewModel = new LogSessionViewModel(registry);
        InitializeComponent();

        Source = source;
        _manager = manager;
        Title = $"Logs - {source.Key}";
        SourceTitleText.Text = source.Key;
        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppWindow.Resize(new Windows.Graphics.SizeInt32(900, 600));

        ViewModel.Attach(source);
        Closed += OnClosed;
    }

    /// <summary>The Log Source this window mirrors.</summary>
    public LogSource Source { get; }

    /// <summary>Per-view projection of the shared Log Session.</summary>
    public LogSessionViewModel ViewModel { get; }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        ViewModel.Detach();
        _manager.HandleClosed(Source);
    }
}

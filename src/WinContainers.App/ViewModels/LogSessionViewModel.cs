using WinContainers.Core.Logging;

namespace WinContainers_App.ViewModels;

/// <summary>
/// Thin per-view projection of a shared <see cref="LogSession"/>. It holds only the state this
/// view renders (mirrored text and the status line) and subscribes to the session resolved from
/// the registry while the view is loaded; it never creates or owns the session, so every view of
/// the same Log Source shows the same buffer and navigating away and back keeps the content.
/// </summary>
public sealed class LogSessionViewModel(LogSessionRegistry registry) : ViewModelBase
{
    private readonly LogSessionRegistry _registry = registry;

    private LogSession? _session;
    private LogSessionMirror? _mirror;
    private IDisposable? _subscription;
    private int _renderQueued;
    private string _text = string.Empty;
    private string _statusText = "Stopped";
    private bool _canRetry;
    private string _statusDetails = string.Empty;

    /// <summary>The mirrored shared buffer, one line per entry.</summary>
    public string Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    /// <summary>Human-readable connection state shown in the status line.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>True when the session gave up and the view offers a Retry action.</summary>
    public bool CanRetry
    {
        get => _canRetry;
        private set => SetProperty(ref _canRetry, value);
    }

    /// <summary>Last error reported by the session, if any.</summary>
    public string StatusDetails
    {
        get => _statusDetails;
        private set => SetProperty(ref _statusDetails, value);
    }

    /// <summary>True while this view is subscribed to a session.</summary>
    public bool IsAttached => _session is not null;

    /// <summary>Subscribes this view to the shared session for <paramref name="source"/>.</summary>
    public void Attach(LogSource source)
    {
        Detach();

        var session = _registry.GetOrCreate(source);
        _session = session;
        _mirror = new LogSessionMirror(session);
        _mirror.Changed += OnBufferChanged;
        session.StatusChanged += OnStatusChanged;
        _subscription = session.Subscribe();

        ApplyStatus(session.Status);
        RequestRender();
    }

    /// <summary>Unsubscribes this view; the session and its buffer stay in the registry.</summary>
    public void Detach()
    {
        _subscription?.Dispose();
        _subscription = null;

        if (_session is not null)
        {
            _session.StatusChanged -= OnStatusChanged;
            _session = null;
        }

        if (_mirror is not null)
        {
            _mirror.Changed -= OnBufferChanged;
            _mirror.Dispose();
            _mirror = null;
        }

        ApplyStatus(LogSessionStatus.Stopped);
    }

    /// <summary>Restarts a failed session, if it offers a retry.</summary>
    public void Retry() => _session?.Retry();

    private void OnBufferChanged(object? sender, EventArgs e) => RequestRender();

    private void OnStatusChanged(object? sender, LogSessionStatusEventArgs e) => ApplyStatus(e.Status);

    private void ApplyStatus(LogSessionStatus status)
    {
        StatusText = status.State switch
        {
            LogConnectionState.Streaming => "Streaming",
            LogConnectionState.Reconnecting => status.Attempt > 1
                ? $"Reconnecting (attempt {status.Attempt})…"
                : "Reconnecting…",
            LogConnectionState.Polling => "Polling every 3s",
            _ => "Stopped",
        };

        CanRetry = status.State == LogConnectionState.Failed && status.CanRetry;
        StatusDetails = status.Message ?? string.Empty;
    }

    private void RequestRender()
    {
        if (Interlocked.Exchange(ref _renderQueued, 1) == 1)
        {
            return;
        }

        var dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            Render();
            return;
        }

        if (!dispatcher.TryEnqueue(Render))
        {
            Interlocked.Exchange(ref _renderQueued, 0);
        }
    }

    private void Render()
    {
        Interlocked.Exchange(ref _renderQueued, 0);
        Text = _mirror?.Text ?? string.Empty;
    }
}

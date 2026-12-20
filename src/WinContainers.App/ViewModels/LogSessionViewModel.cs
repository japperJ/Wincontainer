using System.Globalization;
using WinContainers.Core.Logging;
using WinContainers_App.Services;

namespace WinContainers_App.ViewModels;

/// <summary>
/// Thin per-view projection of a shared <see cref="LogSession"/>. It holds only the state this
/// view renders (mirrored text, status line, pause/wrap/filter toggles) and subscribes to the
/// session resolved from the registry while the view is loaded; it never creates or owns the
/// session, so every view of the same Log Source shows the same buffer and navigating away and
/// back keeps the content.
/// </summary>
/// <remarks>
/// The Output source is projected from the shared <see cref="IOutputService"/> instead, so its
/// history, level filter, and clear behave exactly like the Output pane. Explicit pause freezes
/// the rendered text while the underlying buffer keeps filling; manual scrolling only suspends
/// auto-scroll and resumes when the user returns to the end.
/// </remarks>
public sealed class LogSessionViewModel : ViewModelBase
{
    private readonly LogSessionRegistry _registry;
    private readonly LogWindowTracker _tracker;
    private readonly IOutputService _output;
    private readonly LogTailState _tail = new();

    private LogSession? _session;
    private LogSessionMirror? _mirror;
    private IDisposable? _subscription;
    private LogSource? _source;
    private string _text = string.Empty;
    private string _statusText = "Stopped";
    private bool _canRetry;
    private string _statusDetails = string.Empty;
    private bool _isRemoved;
    private bool _isPaused;
    private bool _isWrapped = true;
    private bool _isAlwaysOnTop;
    private bool _isDetached;
    private string _levelFilter = "All";
    private int _renderPending;

    public LogSessionViewModel(LogSessionRegistry registry, LogWindowTracker tracker, IOutputService output)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(output);

        _registry = registry;
        _tracker = tracker;
        _output = output;
    }

    /// <summary>Raised when the view should scroll to the newest line.</summary>
    public event EventHandler? ScrollToEndRequested;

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

    /// <summary>True when the Log Source is gone for good; the final lines stay visible.</summary>
    public bool IsRemoved
    {
        get => _isRemoved;
        private set => SetProperty(ref _isRemoved, value);
    }

    /// <summary>True while the user has explicitly paused tailing.</summary>
    public bool IsPaused
    {
        get => _isPaused;
        private set => SetProperty(ref _isPaused, value);
    }

    /// <summary>True when long lines wrap.</summary>
    public bool IsWrapped
    {
        get => _isWrapped;
        private set => SetProperty(ref _isWrapped, value);
    }

    /// <summary>True when the Log Window stays above other windows.</summary>
    public bool IsAlwaysOnTop
    {
        get => _isAlwaysOnTop;
        set => SetProperty(ref _isAlwaysOnTop, value);
    }

    /// <summary>True while a Log Window mirrors this source.</summary>
    public bool IsDetached
    {
        get => _isDetached;
        private set => SetProperty(ref _isDetached, value);
    }

    /// <summary>True when this view reads the Output feed.</summary>
    public bool IsOutputSource => _source?.Kind == LogSourceKind.Output;

    /// <summary>The source this view is attached to, if any.</summary>
    public LogSource? Source => _source;

    /// <summary>True while this view is subscribed to a source.</summary>
    public bool IsAttached => _source is not null;

    /// <summary>Level filters offered for the Output source.</summary>
    public IReadOnlyList<string> LevelFilters => LogLevelFilters.Labels;

    /// <summary>Selected Output level filter.</summary>
    public string LevelFilter
    {
        get => _levelFilter;
        set
        {
            if (SetProperty(ref _levelFilter, string.IsNullOrWhiteSpace(value) ? "All" : value))
            {
                Render(force: true);
            }
        }
    }

    /// <summary>Text copied by the Copy action: the current rendered buffer.</summary>
    public string CopyText => Text;

    /// <summary>Subscribes this view to the shared session for <paramref name="source"/>.</summary>
    public void Attach(LogSource source)
    {
        Detach();

        _source = source;
        _tracker.OpenChanged += OnWindowsChanged;

        if (source.Kind == LogSourceKind.Output)
        {
            AttachOutput();
        }
        else
        {
            AttachContainer(source);
        }

        RefreshDetached();
    }

    /// <summary>Unsubscribes this view; the session and its buffer stay in the registry.</summary>
    public void Detach()
    {
        _tracker.OpenChanged -= OnWindowsChanged;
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

        if (_source is not null)
        {
            _output.OutputWritten -= OnOutputWritten;
            _output.OutputCleared -= OnOutputCleared;
        }

        _source = null;
        IsRemoved = false;
        ApplyStatus(LogSessionStatus.Stopped);
    }

    /// <summary>Restarts a failed session, if it offers a retry.</summary>
    public void Retry() => _session?.Retry();

    /// <summary>Holds the rendered view, or releases the hold and catches up.</summary>
    public void TogglePause()
    {
        if (_tail.IsPaused)
        {
            _tail.Resume();
            IsPaused = false;
            Render(force: true);
            ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            _tail.Pause();
            IsPaused = true;
        }
    }

    /// <summary>Flips word wrap and returns the new value.</summary>
    public bool ToggleWrap()
    {
        IsWrapped = !IsWrapped;
        return IsWrapped;
    }

    /// <summary>Sets word wrap without toggling (used when restoring saved preferences).</summary>
    public void SetWrap(bool value) => IsWrapped = value;

    /// <summary>Empties the buffer only: a container's logs are never touched.</summary>
    public void Clear()
    {
        if (IsOutputSource)
        {
            // The Output source is the shared Output service, matching the Output pane's clear.
            _output.Clear();
            return;
        }

        _session?.Clear();
        ForceRender();
    }

    /// <summary>Records a user scroll so auto-scroll can suspend or resume.</summary>
    public void NotifyScrolled(bool atBottom) => _tail.OnUserScrolled(atBottom);

    private void AttachContainer(LogSource source)
    {
        var session = _registry.GetOrCreate(source);
        _session = session;
        _mirror = new LogSessionMirror(session);
        _mirror.Changed += OnBufferChanged;
        session.StatusChanged += OnStatusChanged;
        _subscription = session.Subscribe();

        ApplyStatus(session.Status);
        Render(force: true);
    }

    private void AttachOutput()
    {
        _output.OutputWritten += OnOutputWritten;
        _output.OutputCleared += OnOutputCleared;
        StatusText = "Output";
        Render(force: true);
    }

    private void OnWindowsChanged(object? sender, EventArgs e) => RefreshDetached();

    private void RefreshDetached()
    {
        IsDetached = _source is { } source && _tracker.IsOpen(source);
    }

    private void OnBufferChanged(object? sender, EventArgs e) => ScheduleRender();

    private void OnOutputWritten(object? sender, OutputWrittenEventArgs e) => ScheduleRender();

    private void OnOutputCleared(object? sender, EventArgs e) => Render(force: true);

    private void OnStatusChanged(object? sender, LogSessionStatusEventArgs e) => ApplyStatus(e.Status);

    /// <summary>
    /// Coalesces a burst of buffer changes into one render per dispatcher tick, so a fast stream
    /// costs one full-buffer rebuild instead of one per appended line. The render reads the
    /// latest snapshot, so skipping intermediate ticks never loses content.
    /// </summary>
    private void ScheduleRender()
    {
        if (Interlocked.Exchange(ref _renderPending, 1) == 1)
        {
            return;
        }

        var dispatcher = Dispatcher;
        if (dispatcher is null)
        {
            _renderPending = 0;
            Render();
            return;
        }

        if (!dispatcher.TryEnqueue(() =>
            {
                _renderPending = 0;
                Render();
            }))
        {
            _renderPending = 0;
        }
    }

    private void ApplyStatus(LogSessionStatus status)
    {
        IsRemoved = status.IsRemoved;
        StatusText = status.IsRemoved
            ? "Container removed"
            : status.State switch
            {
                LogConnectionState.Streaming => "Streaming",
                LogConnectionState.Reconnecting => status.Attempt > 1
                    ? $"Reconnecting (attempt {status.Attempt})."
                    : "Reconnecting.",
                LogConnectionState.Polling => PollingText(),
                LogConnectionState.Failed => "Failed",
                _ => "Stopped",
            };

        CanRetry = status.State == LogConnectionState.Failed && status.CanRetry && !status.IsRemoved;
        StatusDetails = status.Message ?? string.Empty;

        if (status.IsRemoved)
        {
            ReleasePauseAndRender();
        }
    }

    private void ForceRender()
    {
        var dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            Render(force: true);
            return;
        }

        dispatcher.TryEnqueue(() => Render(force: true));
    }

    private void ReleasePauseAndRender()
    {
        var dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            UnpauseAndRender();
            return;
        }

        dispatcher.TryEnqueue(UnpauseAndRender);
    }

    private void UnpauseAndRender()
    {
        if (_tail.IsPaused)
        {
            _tail.Resume();
            IsPaused = false;
        }

        Render(force: true);
    }

    private string PollingText()
    {
        var interval = _session?.PollInterval;
        return interval is { } value && value > TimeSpan.Zero
            ? $"Polling every {value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}s"
            : "Polling";
    }

    private void Render(bool force = false)
    {
        if (_source is null)
        {
            return;
        }

        if (IsPaused && !force)
        {
            // The buffer keeps filling; the view stays where the user paused it.
            return;
        }

        Text = IsOutputSource ? RenderOutput() : _mirror?.Text ?? string.Empty;

        if (_tail.ShouldAutoScroll)
        {
            ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private string RenderOutput()
    {
        var minimum = LogLevelFilters.MinimumLevel(LevelFilter);
        var lines = _output.History
            .Where(entry => entry.Level >= minimum)
            .Select(entry => entry.Message);
        return string.Join(Environment.NewLine, lines);
    }
}

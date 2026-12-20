using System.Text;

namespace WinContainers.Core.Logging;

/// <summary>
/// UI-agnostic projection of one <see cref="LogSession"/> buffer as plain text. Several mirrors
/// of the same session render identical content, and a mirror created after lines were buffered
/// seeds from the snapshot, so navigating away and back does not lose the view.
/// </summary>
/// <remarks>
/// The text is rebuilt lazily from the session snapshot the next time <see cref="Text"/> is read
/// after a change, so a burst of appended lines costs one rebuild per reader instead of one per
/// line. <see cref="Changed"/> is raised on the thread that changed the session; consumers are
/// responsible for marshalling it to their UI thread.
/// </remarks>
public sealed class LogSessionMirror : IDisposable
{
    private readonly object _gate = new();
    private readonly LogSession _session;

    private string _text = string.Empty;
    private bool _dirty = true;
    private bool _disposed;

    public LogSessionMirror(LogSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        _session = session;
        _session.LinesAppended += OnSessionChanged;
        _session.BufferCleared += OnSessionChanged;
    }

    /// <summary>Current buffer content, one line per entry.</summary>
    public string Text
    {
        get
        {
            lock (_gate)
            {
                // Once disposed the mirror stops following the session: it returns the last
                // rendered text even if a change was marked dirty just before disposal.
                if (!_disposed && _dirty)
                {
                    _text = Render(_session.Snapshot());
                    _dirty = false;
                }

                return _text;
            }
        }
    }

    /// <summary>Raised after the session buffer changed; read <see cref="Text"/> for the new value.</summary>
    public event EventHandler? Changed;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _session.LinesAppended -= OnSessionChanged;
        _session.BufferCleared -= OnSessionChanged;
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                // An event already in flight when Dispose ran must not re-dirty the mirror.
                return;
            }

            _dirty = true;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string Render(IReadOnlyList<LogLine> lines)
    {
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(Environment.NewLine);
            }

            builder.Append(lines[i].Text);
        }

        return builder.ToString();
    }
}

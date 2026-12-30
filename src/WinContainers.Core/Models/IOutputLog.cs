namespace WinContainers.Core.Models;

public enum OutputLogLevel
{
    Debug,
    Info,
    Warning,
    Error
}

public sealed record OutputLogEntry(OutputLogLevel Level, string Message);

public interface IOutputLog
{
    IReadOnlyList<OutputLogEntry> Entries { get; }
    void Write(OutputLogLevel level, string message);
    void Clear();
}

public sealed class OutputLog : IOutputLog
{
    private const int MaxEntries = 1000;
    private readonly object _sync = new();
    private readonly List<OutputLogEntry> _entries = [];

    public IReadOnlyList<OutputLogEntry> Entries
    {
        get
        {
            lock (_sync)
            {
                return _entries.ToArray();
            }
        }
    }

    public void Write(OutputLogLevel level, string message)
    {
        lock (_sync)
        {
            if (_entries.Count >= MaxEntries)
            {
                _entries.RemoveAt(0);
            }

            _entries.Add(new OutputLogEntry(level, message));
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }
}

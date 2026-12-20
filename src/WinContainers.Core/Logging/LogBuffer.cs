namespace WinContainers.Core.Logging;

/// <summary>
/// Thread-safe bounded buffer of log lines. It is capped by line count and by UTF-8 byte
/// size, whichever is hit first, and reports evictions through a single
/// <see cref="LogLineKind.DropMarker"/> line at the front of every snapshot.
/// </summary>
public sealed class LogBuffer
{
    private readonly object _gate = new();
    private readonly Queue<LogLine> _lines = new();
    private readonly int _maxLines;
    private readonly long _maxBytes;

    private long _bytes;
    private int _dropped;

    public LogBuffer(int maxLines, long maxBytes)
    {
        if (maxLines < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLines), maxLines, "The line cap must be positive.");
        }

        if (maxBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes), maxBytes, "The byte cap must be positive.");
        }

        _maxLines = maxLines;
        _maxBytes = maxBytes;
    }

    /// <summary>Number of retained source lines, excluding the drop marker.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _lines.Count;
            }
        }
    }

    /// <summary>Number of lines evicted since the last <see cref="Clear"/>.</summary>
    public int DroppedCount
    {
        get
        {
            lock (_gate)
            {
                return _dropped;
            }
        }
    }

    /// <summary>UTF-8 byte size of the retained source lines, excluding the drop marker.</summary>
    public long ByteCount
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    /// <summary>Appends one line and evicts older lines when a cap is exceeded.</summary>
    public void Append(LogLine line)
    {
        lock (_gate)
        {
            _lines.Enqueue(line);
            _bytes += line.ByteCount;
            TrimLocked();
        }
    }

    /// <summary>Appends several lines and trims once.</summary>
    public void AppendRange(IEnumerable<LogLine> lines)
    {
        lock (_gate)
        {
            foreach (var line in lines)
            {
                _lines.Enqueue(line);
                _bytes += line.ByteCount;
            }

            TrimLocked();
        }
    }

    /// <summary>Returns an immutable copy of the current content, drop marker first.</summary>
    public IReadOnlyList<LogLine> Snapshot()
    {
        lock (_gate)
        {
            if (_dropped == 0)
            {
                return _lines.ToArray();
            }

            var snapshot = new LogLine[_lines.Count + 1];
            snapshot[0] = LogLine.DropMarker(_dropped);
            _lines.CopyTo(snapshot, 1);
            return snapshot;
        }
    }

    /// <summary>
    /// Returns up to <paramref name="count"/> of the most recent normal line texts, oldest first.
    /// Control lines such as separators and drop markers are omitted.
    /// </summary>
    public IReadOnlyList<string> TailNormalTexts(int count)
    {
        if (count <= 0)
        {
            return [];
        }

        lock (_gate)
        {
            var texts = new List<string>(Math.Min(count, _lines.Count));
            foreach (var line in _lines.Reverse())
            {
                if (line.Kind != LogLineKind.Normal)
                {
                    continue;
                }

                texts.Add(line.Text);
                if (texts.Count == count)
                {
                    break;
                }
            }

            texts.Reverse();
            return texts;
        }
    }

    /// <summary>Discards every retained line and resets the drop marker.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _lines.Clear();
            _bytes = 0;
            _dropped = 0;
        }
    }

    private void TrimLocked()
    {
        while (_lines.Count > 0 && (_lines.Count > _maxLines || _bytes > _maxBytes))
        {
            var removed = _lines.Dequeue();
            _bytes -= removed.ByteCount;
            _dropped++;
        }
    }
}

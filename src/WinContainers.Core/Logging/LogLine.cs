using System.Text;

namespace WinContainers.Core.Logging;

/// <summary>
/// What a buffered line represents.
/// </summary>
public enum LogLineKind
{
    /// <summary>A line produced by the log source.</summary>
    Normal,

    /// <summary>An inserted marker such as a restart separator.</summary>
    Separator,

    /// <summary>The single marker reporting how many older lines were evicted.</summary>
    DropMarker,
}

/// <summary>
/// One line held by a Log Session buffer.
/// </summary>
public readonly record struct LogLine(string Text, LogLineKind Kind = LogLineKind.Normal)
{
    /// <summary>UTF-8 byte size of <see cref="Text"/>, the unit used by the buffer cap.</summary>
    public int ByteCount => Encoding.UTF8.GetByteCount(Text);

    /// <summary>The marker inserted when the buffer evicts older lines.</summary>
    public static LogLine DropMarker(int droppedCount) =>
        new($"... {droppedCount} older lines dropped ...", LogLineKind.DropMarker);

    /// <summary>A separator inserted between log runs, for example after a restart.</summary>
    public static LogLine Separator(string text) => new(text, LogLineKind.Separator);
}

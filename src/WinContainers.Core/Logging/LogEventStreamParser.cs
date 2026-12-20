using System.Text.Json;

namespace WinContainers.Core.Logging;

/// <summary>
/// Incrementally parses a server-sent event stream of log lines. It tracks the current
/// <c>event:</c> field so only log events become log lines; control events such as the trailing
/// <c>exit</c> event are consumed and ignored instead of being shown as a bogus log line.
/// </summary>
/// <remarks>
/// Feed it one line at a time. A blank line ends an event and resets the tracked event name, a
/// line starting with <c>:</c> is a comment, and a <c>data:</c> line belonging to the <c>log</c>
/// event (or to an event with no explicit name) yields its <c>line</c> field, or the raw payload
/// when it is not JSON.
/// </remarks>
public sealed class LogEventStreamParser
{
    private const string DefaultEvent = "log";

    private string? _eventName;

    /// <summary>
    /// Consumes one raw SSE line. Returns true with <paramref name="logLine"/> set when the line
    /// completes part of a log event; returns false for comments, framing, and control events.
    /// </summary>
    public bool TryAccept(string line, out string logLine)
    {
        logLine = string.Empty;

        if (line.Length == 0)
        {
            _eventName = null;
            return false;
        }

        if (line[0] == ':')
        {
            return false;
        }

        var (field, value) = SplitField(line);
        switch (field)
        {
            case "event":
                _eventName = value;
                return false;
            case "data":
                if (!IsLogEvent(_eventName))
                {
                    return false;
                }

                logLine = ExtractLine(value) ?? value;
                return true;
            default:
                return false;
        }
    }

    private static bool IsLogEvent(string? eventName) =>
        eventName is null || string.Equals(eventName, DefaultEvent, StringComparison.Ordinal);

    private static (string Field, string Value) SplitField(string line)
    {
        var colon = line.IndexOf(':');
        if (colon < 0)
        {
            return (line, string.Empty);
        }

        var field = line[..colon];
        var value = line[(colon + 1)..];
        if (value.Length > 0 && value[0] == ' ')
        {
            value = value[1..];
        }

        return (field, value);
    }

    private static string? ExtractLine(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("line", out var element)
                && element.ValueKind == JsonValueKind.String)
            {
                return element.GetString();
            }
        }
        catch (JsonException)
        {
            // Not JSON: the payload itself is the log line.
        }

        return null;
    }
}

using System.Text.Json;

namespace WinContainers.Core.Logging;

/// <summary>
/// Incrementally parses a server-sent event stream of log lines. It tracks the current
/// <c>event:</c> field so only log events become log lines; control events such as the trailing
/// <c>exit</c> event are consumed instead of being shown as a bogus log line.
/// </summary>
/// <remarks>
/// Feed it one line at a time. A blank line ends an event and resets the tracked event name, a
/// line starting with <c>:</c> is a comment, and a <c>data:</c> line belonging to the <c>log</c>
/// event (or to an event with no explicit name) yields its <c>line</c> field, or the raw payload
/// when it is not JSON. The trailing <c>exit</c> event is captured in <see cref="ExitCode"/> and
/// <see cref="ExitError"/>.
/// </remarks>
public sealed class LogEventStreamParser
{
    private const string DefaultEvent = "log";
    private const string ExitEvent = "exit";

    private string? _eventName;

    /// <summary>Exit code reported by the trailing exit event, or null when absent or unknown.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>Error text reported by the trailing exit event, if any.</summary>
    public string? ExitError { get; private set; }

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
                    if (string.Equals(_eventName, ExitEvent, StringComparison.Ordinal))
                    {
                        CaptureExit(value);
                    }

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

    private void CaptureExit(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (document.RootElement.TryGetProperty("exitCode", out var code)
                && code.ValueKind == JsonValueKind.Number
                && code.TryGetInt32(out var exitCode))
            {
                ExitCode = exitCode;
            }

            if (document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String)
            {
                ExitError = error.GetString();
            }
        }
        catch (JsonException)
        {
            // Not JSON: exit details stay unknown.
        }
    }
}

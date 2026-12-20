using System.Text.Json;

namespace WinContainers.Service.Host;

/// <summary>
/// Formats the server-sent events written by the container log stream endpoint. Each log line is
/// JSON-encoded so carriage returns, newlines, and NULs from the runtime can never break the SSE
/// framing.
/// </summary>
internal static class SseLogEvent
{
    public static string FormatLog(string line) =>
        $"event: log\ndata: {JsonSerializer.Serialize(new { line })}\n\n";

    public static string FormatExit(int? exitCode, string? error) =>
        $"event: exit\ndata: {JsonSerializer.Serialize(new { exitCode, error })}\n\n";
}

using WinContainers.Core.Models;

namespace WinContainers_App.Services;

public sealed class OutputService : IOutputService, IApiRequestLogger, IOutputLog
{
    private static readonly Lazy<OutputService> _instance = new(() => new());
    private readonly OutputLog _outputLog = new();
    public static OutputService Instance => _instance.Value;

    public OutputService() { }

    public event EventHandler<OutputWrittenEventArgs>? OutputWritten;
    public event EventHandler? OutputCleared;

    public string LastOutput => _outputLog.Entries.LastOrDefault()?.Message ?? string.Empty;
    public IReadOnlyList<(LogLevel Level, string Message)> History => _outputLog.Entries
        .Select(entry => (ToLogLevel(entry.Level), entry.Message))
        .ToArray();
    public IReadOnlyList<OutputLogEntry> Entries => _outputLog.Entries;
    public bool ApiLoggingEnabled { get; set; }
    public bool RemoteApiLoggingEnabled { get; set; }
    public bool McpEnabled { get; set; } = true;
    public bool AllowRemoteApiAccess { get; set; } = true;
    public bool McpLoggingEnabled { get; set; } = true;
    public void Write(string text) => Write(text, LogLevel.Info);

    public void Write(string text, LogLevel level)
    {
        _outputLog.Write(ToOutputLogLevel(level), text);
        OutputWritten?.Invoke(this, new OutputWrittenEventArgs(text, level));
    }

    public void Clear()
    {
        _outputLog.Clear();
        OutputCleared?.Invoke(this, EventArgs.Empty);
    }

    void IOutputLog.Clear() => Clear();

    public void LogRequest(string method, string path, string remoteIp, bool isRemote)
    {
        if (string.Equals(path, "/api/output", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!ApiLoggingEnabled)
        {
            return;
        }

        if (RemoteApiLoggingEnabled && !isRemote)
        {
            return;
        }

        Write($"[API][Remote:{isRemote}] {method} {path} from {remoteIp}", LogLevel.Info);
    }

    public void LogMcpRequest(string methodInfo, string remoteIp, bool isRemote, string? outcome)
    {
        if (!McpLoggingEnabled)
        {
            return;
        }

        var suffix = string.IsNullOrWhiteSpace(outcome) ? string.Empty : $" -> {outcome}";
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        Write($"[MCP][Remote:{isRemote}] {timestamp} {methodInfo} from {remoteIp}{suffix}", LogLevel.Info);
    }

    public void Write(OutputLogLevel level, string message) => Write(message, ToLogLevel(level));

    private static LogLevel ToLogLevel(OutputLogLevel level) => level switch
    {
        OutputLogLevel.Debug => LogLevel.Debug,
        OutputLogLevel.Info => LogLevel.Info,
        OutputLogLevel.Warning => LogLevel.Warning,
        OutputLogLevel.Error => LogLevel.Error,
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, null)
    };

    private static OutputLogLevel ToOutputLogLevel(LogLevel level) => level switch
    {
        LogLevel.Debug => OutputLogLevel.Debug,
        LogLevel.Info => OutputLogLevel.Info,
        LogLevel.Warning => OutputLogLevel.Warning,
        LogLevel.Error => OutputLogLevel.Error,
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, null)
    };
}
